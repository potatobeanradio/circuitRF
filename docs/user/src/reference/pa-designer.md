---
title: The PA Designer
slug: reference/pa-designer.html
doc-kind: Reference Guide
breadcrumb: Docs > Reference > PA Designer
lede: A single-path or Doherty power amplifier from its specification to a placed, simulated and linearized circuit, with the working behind every number.
keywords: Doherty, power amplifier, PA, single path, class AB, class B, load-pull, load line, back-off, OBO, load modulation, combining node, current ratio, peaking, class C, load lines, efficiency ledger, scoreboard, periphery, die plan, Cds, shunt wires, baseband, package, bond wires, splitter, driver, lineup, three-way, linearized efficiency, DPD, Place, Update Schematic, plugin
---

<nav class="toc">
<h2>On this page</h2>
<ol>
<li><a href="#what">What it is</a></li>
<li><a href="#open">Opening it</a></li>
<li><a href="#types">Two kinds of amplifier</a></li>
<li><a href="#window">The window</a></li>
<li><a href="#decisions">The rules it keeps</a></li>
<li><a href="#target">Target</a></li>
<li><a href="#form">Form Factor</a></li>
<li><a href="#class">Load and Class: a single path</a></li>
<li><a href="#arch">Architecture: a Doherty</a></li>
<li><a href="#devices">Device Effects</a></li>
<li><a href="#networks">Output Assembly and Input</a></li>
<li><a href="#module">Module</a></li>
<li><a href="#circuit">Circuit</a></li>
<li><a href="#loadpull">Load-pull</a></li>
<li><a href="#em3d">3D EM</a></li>
<li><a href="#review">Review</a></li>
<li><a href="#linearized">Linearized</a></li>
<li><a href="#explain">Explain: the working behind each number</a></li>
<li><a href="#limits">What is not built yet</a></li>
<li><a href="#headless">The same thing from the command line</a></li>
</ol>
</nav>

## What it is {#what}

The **PA Designer** takes a power amplifier, class AB or Doherty, from a specification (power, bands, signal, process) to
real devices, output and input networks, a placed circuit that harmonic balance runs, and its efficiency
once linearized. It says at each step what was given up and why. It is not a simulator: every nonlinear, modulated or EM
number comes from a circuitRF analysis you can open. Its own numbers come from an instant evaluator, and **Explain**
shows the formula behind each one, so you can reproduce it by hand.

The same tool serves a discrete or packaged-transistor designer, a board designer using a bought part, an MMIC designer
and a module designer. They differ only in which parts of each output path are locked.

The worked examples are [Class AB, a packaged device on a board](../examples/index.html#ex-class-ab-packaged),
[Doherty, a packaged device on a board](../examples/index.html#ex-doherty-packaged),
[Doherty MMIC, 3.5 GHz](../examples/index.html#ex-doherty-mmic-3-5-ghz), [Doherty MMIC, 28 GHz](../examples/index.html#ex-doherty-mmic-28-ghz) and
[Doherty, a module with its driver](../examples/index.html#ex-doherty-module).

## Opening it {#open}

The Designer is a [plugin](plugins.html): **Tools ▸ Plugins ▸ Design ▸ PA Designer**. The **Tools Menu** column in Settings ▸ Plugins
moves it up to the Tools menu itself. In a source build, build
`src/PaDesignerPlugin` and use **Settings ▸ Plugins ▸ Link Folder…** on that folder. A design is a document,
`name.cpa`, holding every value you set and what the buttons computed. Open one like any other document.

## Two kinds of amplifier {#types}

**Amplifier**, the first choice on *Target*, is **Single path** or **Doherty**. The page then shows only what that kind has.

| | Single path | Doherty |
|---|---|---|
| Is | One device, class B to class AB, with or without a driver | A main and a peaking device that share the load |
| Best for | Simple, flat gain, wide bands, signals with low peaks | Efficiency at an average power well below the peak |
| Its own steps | [Load and Class](#class) | [Architecture](#arch), [Pinout](#pinout), *Doherty Friendly* |
| Its device is called | *final* | *main* and *peaking* |

- **Not sure which?** The *Class* tab of a single path draws the efficiency of an ideal Doherty beside its own.
- **Changing the kind** keeps the target, form factor, process, driver, models, board and EM settings, and starts the rest again. One Undo takes it back. Placed cells stay until you press Place.
- *New* asks for the kind first. Without a window: `--set "amplifier=Single path"`.
- Where the sections below name the main and the peaking device, a single path has one row, one column or one curve: its *final*.

## The window {#window}

- **The toolbar**, along the top: the document's commands, one glyph per plot (its name is the tooltip; a plot with nothing to
  show is greyed), and the **Drive** and **Frequency** sliders, and [**Version**](#versions). Double-click a slider's value to type it. Frequency has
  a notch at each band's edges, a shorter one at each band's centre, and Drive one at every 0.25; a drag near one lands on it.
  Double-click the Frequency thumb to go to the centre of the band. Drag the toolbar's bottom edge to size it.
- **Steps**, down the left. You can enter at any step and go back at any time. A step's buttons are at the top of its page.
- **A step's colour** is green when its answer is current and meets its limits, amber when it is current and misses one. Most steps answer as you type. Three wait
  for a button: **Output Assembly** for **Optimize**, **Input** for **Design input**, **Circuit** for **Place** or **Run**. Until then the
  later steps use a quick estimate, so you can read every plot without them.
- **Scoreboard**, the last step: each specification's worst value in the band against its target, green, yellow, orange or red. The
  step itself shows the worst of them.
- **The efficiency ledger**, at the foot: average efficiency after each real effect is added, in a fixed order (ideal
  architecture at band centre, over the band, knee voltage, a Doherty's peaking off-state loading, output network, harmonics,
  nonlinear models, then L1 to L4 of [Linearized](#linearized)). The rows add up, so the largest loss is plain.
- **Notes** say what is wrong in circuit terms, with the number and the frequency: *At 1805 MHz the main sees
  7.56 + j3.03 Ω instead of 8.0 Ω at 8 dB back-off.*
- **Two cursors**, drive and frequency, shared by every plot. Drag the drive cursor and the load lines of both devices
  move together while the point walks along the efficiency curve and the loads walk on the Smith chart.

| Plot tab | Shows |
|---|---|
| **Load lines** | Drain current against drain voltage at each current generator, up to the drive cursor |
| **V, I vs drive** | Each device's fundamental V and I and its DC current against drive, each divided by its maximum |
| **Class** | A single path's ideal efficiency against output power for its class and load, with class B and an ideal Doherty beside it |
| **Load modulation** | A Doherty: the load each device sees over drive, on a Smith chart normalised to its own Ropt |
| **η vs Pout** | Efficiency against output power, one curve per frequency, with the signal's power distribution behind it |
| **η vs f** | Efficiency at the back-off output power over frequency, with peak power on the same plot |
| **Combining node** | The load where the two paths join, over the band, against the ideal one |
| **Band map** | Frequency across, back-off down, efficiency as contours |
| **AM-AM, AM-PM** | Gain and phase against output power, per frequency |
| **Level 2** | The device laws extracted from a nonlinear model, against drive |
| **Baseband** | The impedance at each current generator from DC to the widest carrier spacing |
| **Input Γ**, **Gate bias** | Each gate's reflection over drive; average efficiency against the peaking gate bias |
| **Trade-offs** | Worst efficiency at back-off against bandwidth, one point per candidate |
| **Load-pull** | Power and efficiency contours at each plane, with the design's load on them ([below](#loadpull)) |
| **Driver loads** | The driver's power and efficiency contours, with the load the Doherty's input presents |
| **HB drive-up**, **HB map** | Harmonic balance of the placed circuit laid over the evaluator |
| **Explain** | Quantity, value, working, assumptions and device level of every number ([below](#explain)) |

## The rules it keeps {#decisions}

1. **One design, refined.** Moving from theory to real devices replaces parts of the same design. The same plots are
   drawn at every level, so two levels can be laid over each other.
2. **Plots are at the current generator first**, where the architecture is decided; the package plane is on request.
3. **Each output path is a chain of segments**, each locked or free. That is how one tool serves all four designers.
4. **Back-off means output power below the *specified* peak**, the same number of watts at every frequency. Back-off
   from the peak reached at each frequency is a second view, always labelled.
5. **A bandwidth is never quoted without its conditions**: the efficiency floor at the back-off (60 %), the peak-power
   tolerance (1 dB) and the number of inputs. With stated bands, the worst value inside them is reported and the gaps do
   not count.
6. **No swing beyond the device.** When a drain voltage would pass its maximum swing, the current is reduced until it does not,
   and the lost power is shown.
7. **RF bandwidth and signal bandwidth are two numbers.** The second is set by the baseband impedance of the bias
   networks and limits linearization.
8. **The Designer and the schematic stay in step, and neither overwrites the other in silence.** A value changed by
   hand is listed as a conflict, never replaced without asking.
9. **Parallel dies are placed one by one**, never merged into one larger device, so the odd mode stays in the
   simulation.
10. **The output network is one network, from the dies to 50 Ω**, solved together. The impedance where the paths join
    is one of its variables.
11. **You choose the output match; the Designer advises.** Absorbing Cds, shunt wires, or both is a setting, as is the
    package.
12. **Feedback capacitance is in the calculation from Device Effects on**, so input and output networks are solved together.
13. **Temperature is a limit.** A wire or trace over its limit fails, whatever its efficiency.

## Target {#target}

**Target** takes the kind of amplifier, the power (average or peak), a Doherty's back-off (OBO), the signal (NR 100 MHz, CW or a typed PAPR), the bands,
the ACLR and EVM limits, and the efficiency floor and tolerance.

- **Process**: rated supply, power density (W/mm), Ropt·mm, maximum current per mm and Cds per mm, with gm, Cgs, Cgd, Rin and Roff
  beside them. *48 V GaN* is 48 V, 10 W/mm, 80 Ω·mm and 0.35 pF/mm; *28 V GaN* is approximate.
- **PCB technology** and **Die technology**, on the Process step: what the board and the dies are made of. Each lists the workspace's technologies and circuitRF's
  own, and `…` picks a `.ctech` file; Place copies one the workspace lacks into it. *Plain die* needs no file: a slab of the process's substrate, **Die Thickness** high (100 µm),
  with a bond pad metal under a passivation opening.
- **Drain supplies**, on the Process step: the main's and the peaking devices' rails, 28 V and 48 V say. Below the process's rating
  the swing, power density and Ropt·mm fall with the rail. A placed amplifier on two rails has a VDDP pin for the peaking supply and a DC
  block where the paths join.
- **Power ledger**: the periphery needed, row by row: the rating, output loss, roll-off over the band, compression, and
  a die row; with a range from the spreads you give (1σ of density, loss and roll-off) at a confidence you choose.
- **Die Planner**, a toolbar button with its own window: which die sizes to fabricate to cover a list of products with at most
  so many dies in parallel and a stated oversize.

## Form Factor {#form}

**Form Factor** is what you are building. Pick one and it fills in the settings that usually go with it: process, package, stages, input match,
output wires, splitter and more. A setting you changed yourself is never overwritten, one Undo takes it all back, and the
step's table shows the usual value beside yours.

| Form factor | Starts from | Place writes, beside the schematics |
|---|---|---|
| **High-power discrete** | Flange package, matching capacitors and wires inside it | The packaged product in layout and 3D |
| **DFN** | Leadless plastic package (DFN or QFN), matched on the board | The dies on the pad, wired to the leads, in layout and 3D: gates at the bottom, drains at the top |
| **Laminate module** | 10 × 6 mm module, 26 pads, with driver, lumped splitter | The whole two-stage module on its laminate, once it is designed on the **Module** step; until then its pads, dies, splitter and input matches |
| **MMIC** | Everything on one die, a single path or a two-way Doherty | The die in layout, its bench, and the die mounted for test: see [Die](#die) |

What Place writes is a start: a workspace with the schematics, layout and 3D view connected, for you to finish. A design that does not meet its targets
yet can be placed too.

- **A high-power discrete** starts with one die a device, as many wires as fit on the dies, and what keeps large GaN devices steady: added gate resistance, a low gate wire loop and gate damping. Its input resonance is set 3 % above the
  band's centre and follows the band until you type your own.
- **Wires 0** in a series array or at a gate means as many as fit on the die.
- **Bond wires** start at 1 mil in a DFN, a QFN and a laminate module, and at 2 mil in a flanged package. Change them in the wire tables on *Output Assembly* and *Input*.
- **Package** lists the packages of that family. It makes the later steps use the package's leads and free area.
- **Each path must be unconditionally stable** makes that a requirement. The report's result slide then says pass or fail
  beside the other goals, or *Not required*. It starts on for a high-power discrete and a DFN, which are matched partly on the board, and off for a laminate module and an MMIC.
- **Input loss allowed for it** lets a path pass that is not stable by itself but would be with no more loss than this at its input. The full Doherty must be stable without it. 0 dB asks for paths that are stable as drawn.
- **Gate damping**, on the Circuit step, steadies each gate on the board. *R* goes in the input line; *L* and *C* in series carry the band past it. At 0 they are worked out as sold values that resonate at the band's centre; if you type them, make them resonate there.
  Count the board lines that reach them, about 1.7 nH on a 20 mil board: at 2.14 GHz use 3 nH with 1.2 pF. *Design board* stops and says where they resonate if that is more than 8 % off. They need 5 mm of the input.
  *Feed* is the gate bias line's length in degrees and the resistor behind it. *R* at 0 leaves the damping out. Press **Design board** after a change.
- Which pads of a leadless package are the gates and drains is on the [Pinout](#pinout) step. Give each device a bias lead there too (*Main baseband*, *Peaking baseband*): a drain with none is supplied by a thin line
  on the board from the start of its output line. Board lines are kept clear of the pads beside them, used or not.
- **A module's laminate** is circuitRF's *Module Laminate 4-Layer*: four metals, 75 µm filled vias, and **bar vias** stacked under each die down
  to the ground pad to take the heat out. The stack, the pinout and the outline are typical values, not one process's: edit the technology, or pick your
  own as **PCB technology**.
- **Chip parts**, on the Input step, is the case size of a module's lumped parts, 008004 to 0402. The *lumped Wilkinson* splitter is made of them, and so are the input
  matches. An input **IPD** beside each die works in a module too.
- The **Module** step designs the rest: driver, combiner, output match, drain feeds and bias routes.

## Pinout {#pinout}

Which pin of the package does what. The picture is the package from above, each pin in its function's colour.

| Package | **Standard** | Other choices |
|---|---|---|
| Laminate module | The module's own 26 pins | Ready-made pinouts, or **Typed** |
| Leadless (DFN, QFN) | One side gates, the other drains | **Typed** |
| Leads or flange | Fixed; nothing to choose | |

- **Typed** opens the table: pick a function for each pin. Start from a ready-made pinout, then change what you need.
- **A module takes only what its routes can reach.** Main drain goes to pin 10, 11 or 12, and peaking drain to 2 or 3. The other signals stay where they are, because the inner-metal routes would cross. Any
  unused pin can be ground. A pinout that cannot be routed is an error naming the function and the pins that work, and nothing is placed.
- **Checks**: every supply, gate and RF pin has a place, RF in is not beside RF out, RF out has ground on both sides, and a supply pin carries no more than 2 A at peak power.
- The names go to the schematic, the layout, LVS and the report's *Pins* slide.
- The 26 pins cannot be mirrored or turned yet.

## Load and Class: a single path {#class}

Where the device is biased, what load it works into, and what that costs.

- **Quiescent current**, in % of the largest current or in mA/mm. 0 is class B, a few % is deep class AB. More of it gives more gain at low power and less efficiency.
- **Load, max η → max P** slides the load between the one of most power and the one of most efficiency, both read at the **Compression at the peak**. The device is sized for the load you pick: towards most efficiency it is wider, with fewer W/mm.
- **2nd harmonic**: the phase of its reflection at the current generator. 180° is a short, the usual target for class AB; 0° is an open.
- **Heat, max W/mm** makes the device wider until its heat at the average power is under this. A class AB device spends more of its power as heat than a Doherty's.

The ideal class B amplifier has 78.5 % at its peak, and its efficiency falls with the square root of the output power: 55.5 % at 3 dB below, 24.8 % at 10 dB below. The knee, the bias and the output network take from that. The table lists the class,
the load line, and the efficiency at the peak and over the signal. **Candidates** compares classes, loads and supplies side by side; **Keep current** adds the one in hand.

**Bias sweep**, a bench of the *Circuit* step, plays gain against drive and the third-order products at several quiescent currents on the placed circuit. Use it to choose the bias.

## Architecture: a Doherty {#arch}

**Two-way**: OBO and the size ratio **main : peaking** are the two dials: type `1:1` for a symmetric Doherty, `1:2` for a peaking
device twice the main's size. The sizes are peak currents, so on one rail they are the devices' periphery. The classic ratio, with a flat
gain, follows from the OBO: 1:1 at 6 dB, 1:1.5 at 8 dB. A smaller peaking device than that costs gain (the *gain step*); a larger one puts
the efficiency peak deeper than the OBO, and the Design card says where. With them go the phase
branch, the peaking law (class C or linear from turn-on) and the knee. **Combining node**: the impedance where the paths
join, its slope over frequency, the number of matching sections to 50 Ω and the centre frequency; **Best for this band**
searches the node for the best worst case in the bands. **Advisor** lists changes that would widen it, best first: pick one and press **Try it**. **Three sizes** (`1:1:1`, `1:2:2`)
make it a three-way.

**Candidates** keep several designs side by side: **Keep current**, **Load**, and **Compare**, which lays them over each
other and lists them in one table. **Driver** gives the driver's budget, and with *Stages: with driver*, its size, its
load on its contours with a slider from maximum efficiency to maximum power, the interstage, the lineup and the driver's
stability. **To Chain Budget** writes the lineup as one block of the [RF Chain Budget](chain-budget.html). A driver that is
itself a Doherty is another `.cpa` document, named in *Doherty driver*.

## Device Effects {#devices}

This step sets the ideal devices of the Architecture step against real ones. Devices are described at four levels: **0** ideal current generators; **1** per-mm values (gm, Cgs, Cgd, Rin, Roff, Cds)
with a soft turn-on and a knee; **2** laws extracted against drive from a nonlinear model you pick (**Extract**), or
load-pull data (**Read**); and the nonlinear model itself in the placed circuit.

**Extract** and **Tune on model** first read the model's drain current against its gate voltage. If *Main Vgs* and *Peaking Vgs* are still at their defaults and those put the main device outside class AB on your model, both are
set from the curve: the main near 1.5 % of the peak current, the peaking below pinch-off by as much as its turn-on needs. A voltage you typed stays, and the message says what it gives and what would suit the model.

The level-1 drain current, which Place writes into every die, is

```
Id = gm · W · s · ln(1 + exp(vg / s)) · tanh((vd − Vknee) / κ)
```

with s = 0.02 V, κ = 0.5 V and Vknee = 7.5 V on the 48 V process. **Output Matching** lists each path's segments from the device
outwards (wire arrays, capacitors, lead, lines) and whether each is locked. **Dies and stability** checks parallel dies for the odd mode and
reads K and μ. *Lg per die* and *Ld per die* are the gate and drain wire inductance of one die: they are used in those two checks only, not in the output match. **Doherty friendly** answers, for a device alone, what efficiency at back-off its inside allows as a main or
peaking device, and how much phase the board must add.

## Output Assembly and Input {#networks}

**Output Assembly** designs what stands between the dies and the output leads: die placement, wires, the blocking capacitor, the T-match capacitor and the baseband
network (decoupling, bias lines, video leads). **Output wires** picks the network: *series wires*, *shunt L* (wires to a blocking capacitor), or *shunt L plus T match*
(a second capacitor between the die and the lead).
**Optimize** searches the network on the evaluator; **Compare** shows what each choice of output wires would give.
**Simulate wires** draws the wire arrays in the package with circuitRF's wire calculation and reports, per array,
the inductance it has against what the network wants: *peaking shunt: 1.19 nH at a 2.0 mm loop, network wants 2.12 nH:
fewer wires, or the blocking capacitor further.* The heat table gives each wire's and trace's temperature against its limit.

**Where the blocking capacitor stands.** *Before the die* puts it between the die and the lead, so the series wires reach over it. In a small package at 3 GHz and above that length costs
efficiency: *beside the die* puts it on the bias lead's side, and the series wires go straight to the lead. *Main die to capacitor* and *Peaking die to capacitor* are the gaps, and *back toward the gate*
moves a capacitor behind the die's drain edge. Both make the shunt wire longer, for one device at a time. A capacitor far enough back has its decoupling part in front of it.

**Lines join at** says whose axis the output lines meet on. The other device's path then has the line across the board.

**Output lines, typed** takes a network you worked out elsewhere: one row for each line, as Ω and degrees at the band's centre, each device's from its lead on, then those after the node.
With rows there the search does not change the lines; the peaking drive's phase and turn-on are still fitted to them. Clear the table to go back to the optimized ones.

**Input** designs the gate matches, the splitter (Wilkinson or coupler, with a delay line in the peaking input), the
peaking gate bias and the phase. **Design input** matches each gate at the break point, at peak, or between, and with a
package matches through the package's gate path.

**An input match inside the package** goes between the gate lead and each die. Pick it under **Input match in package**:

| In package | Is | Bond pads |
|---|---|---|
| *none* | Wires straight from the gate lead to the die | |
| *T match* | Wires to a MOS capacitor, then wires to the gate | 1 |
| *IPD* | An integrated passive device: a capacitor at the gate wires, a series inductor and a second capacitor at the lead wires | 2 |

**Raise gate R to** is the resistance it brings the gate to at the band centre. A value of 0 in the table is worked out, and the line below says
what it came to. Press **Simulate wires** to size the gate wires, then **Design input**. **Bond pads** overrides the number of pads: two have a gap between them, and
an IPD with one has only its shunt capacitor.

**A 2nd harmonic capacitor at the gate** is a MOS capacitor beside the die, on wires of its own from the gate pad to ground through it (the **G3** wires). The two resonate near the second
harmonic and short it at the gate, which can raise efficiency. Turn it on for each device in the table: it usually matters most on the main device, and a new high-power discrete starts with
it there only. A DFN, a QFN and a laminate module have the same table, and start with it off. An MMIC has none.

- **In a laminate module** the capacitor stands on the die's own ground pad, between the die and the gate's land, with a bar via of its own. It needs the module's parts: press **Design module**
  first. With **C** at 0 its value is what resonates with the wires as drawn; **Design module** then tunes it with the module's other parts. The gate's match moves 0.2 mm away from the die.
- **It does not always help.** Compare the result with and without it, each tuned again, before you keep it.

- **C** at 0 starts from 10 pF at 2 GHz, less at a higher frequency, and never more than half of the gate's own capacitance.
- **Resonance ÷ 2f0** says where it resonates. Exactly 1 is seldom the best.
- With **Tune its C and resonance** ticked, **Tune on model** tries half to one and a half times the usual C, and resonances from 0.85 to 1.3 times 2f0. It keeps the pair with the best score at
  the worst frequency in the band, lists what each gains over having none, in points of efficiency less what it loses in gain, peak power and flatness, then draws the wires for it and tunes the rest again. Another C than the usual one has to be clearly better. Untick it to keep the values you typed.
- Its wires share the gate pad with the input match's, so there are fewer of those, and it loads the gate at the fundamental: run **Tune on model** and **Design board** again after turning it on.

## Die {#die}

For the form factor **MMIC**: the transistors, both matches, the splitter, the combiner and the supply feeds on one die. It needs a **Die technology** with capacitors and through-die vias, and a fitted
transistor model. Four steps go with it, in this order.

| Step | What you do there |
|---|---|
| **Die** | Press **Design die**. It tunes the matches with the process's own spirals, capacitors and lines, and says how large the die is |
| **Floor plan** | See the blocks where they will stand, move them, choose the bond pads |
| **Die EM** | Solve the placed metal and correct the design for what it shows |
| **Test mount** | Choose how the die is tested, match the board, solve the wires and the package in 3D |

### Technology and size {#die-size}

circuitRF comes with GaN on silicon carbide in two thicknesses, **100 µm** and **50 µm**. Both are typical values, not one process's. Use 100 µm up to about 18 GHz. Above that use 50 µm: a via through
a thinner die has about half the inductance, and its lines are narrower for the same impedance.

- **Width** and **Height** at 0 give a die as small as its parts allow. Type a size and the page says whether the design fits, and which block is the largest when it does not. It can be placed either way.
- **Output match** and **Input match**: *Lumped* is spirals and capacitors, *Distributed* is lines and stubs, *Loaded line* is lines shortened by capacitors. *Automatic* takes lumped at low frequency,
  where a quarter-wave line is longer than the die, and lines where they are short enough.
- **Where** moves a block off the die. What is off it gets no artwork, so check it in the schematic.
- If the message names a narrow drain strip or feed, use shorter fingers, or set *Target* to heat the design at its average power. A wide inductor costs area.

### Floor plan {#die-floor}

The picture is the die as **Place** will draw it. Move a block with its X and Y, turn it, or pick another arrangement. **Pads** lists each bond pad: its side, its place along the side, its size, whether
it has a ground pad on each side for a probe, and how far in from the edge it stands. **Probe pitch** is the distance from a probed pad to those ground pads.

You can also edit the placed layout itself. Move a block or redraw a line in the `.clay`, save it, and press **Read from layout**: the moves come back into the design. **Place** keeps what you
changed. **Start the layout over** gives it up.

### EM of a die {#die-em}

**Run EM** solves the metal on each side of the transistors, one section at a time, with the capacitors, resistors and transistors left out and put back in the circuit. Changing a capacitor needs no new
solve. A side whose metal did not change is not solved again, so tuning stays quick. Work down this list, and stop when the results are good enough:

1. **Run EM**, mesh *Quick*.
2. **Rematch on EM** moves the capacitors. It solves nothing, so its numbers are a forecast: a capacitor that changed size moved the metal beside it. At 28 GHz the forecast was 0.7 dB high.
3. **Resize from EM** changes lines and spirals too. Then **Place** and **Run EM** again.
4. **Run EM** with the mesh at *Final*, for the numbers you report.
5. **Whole die**, once, to check that the sections do not couple to each other.

### Test mount {#die-mount}

| Tested as | What Place writes |
|---|---|
| **Bare die on probes** | The die's own bench. RF pads have a ground pad on each side |
| **Leadless package on a board** | The die on the package's pad, a wire from each bond pad to the nearest lead that does not cross another, and an evaluation board |
| **Die on a board** | The same with the die on the board's ground and the wires straight to the board's lines |
| **Flip chip on a board** | The die face down on the board, a bump on every pad, the board's lines under the bumps and ground copper with vias at each ground bump |

The evaluation board has a 50 Ω line for each RF side, an open stub to match it, and two capacitors on each supply: 100 pF close to the die and 10 µF further out.

1. Pick the mount and a **PCB technology**. *Shortest RF wires* takes the package that fits the die and gives the shortest RF wires.
2. **Place**, then **Run 3D EM**. It solves the package, the wires or bumps and the start of each board line, with a blank die in place of yours. At 3.5 GHz in an 8 × 8 mm QFN this took 20 seconds and 4 GB,
   at 28 GHz in a 6 × 6 mm one a minute and 6 GB.
3. **Match board** fits the line and the stub of each RF side to that result, then runs the die on probes and the mounted die side by side.
4. **Place** again. The bench whose name ends in `_eval_em_driveup` is the mounted die on its solved wires or bumps.

**Flip chip on a board** asks more of the die than a wire does:

- **Room for the board's copper.** A board can hold a gap of about 0.15 mm, so a 50 Ω line between two ground bumps needs a **Probe pitch** of about 0.45 mm. Supplies on one side need 0.5 mm or more between them. The page says which pads are too close.
- **Ground bumps.** The die's ground is the metal on its back, which is now in the air. It reaches the board only through the die's vias and the bumps on its ground pads. Add *Ground* pads in the **Pads** table: along the edges, and with **In** beside the transistors.
- **Heat leaves through the same bumps.** The page estimates how much warmer than the board the die is at average power, from the bumps, the board's vias and the die's substrate. The transistor's own rise comes on top. A thin die spreads little heat, so bumps far from the transistor help little.
  Gold studs carry heat about three times as well as pillars with solder on them.
- **The board's ground faces the die's lines.** The die's own EM has air there. The page shows the distance. At four times the height of the die's substrate a 50 Ω line loses 2 % of its impedance and 1.5 % of its
  electrical length; at twice, 5 % and 4 %. The **Line Calculator** works it out for a line of yours, with *Shield* at that distance.
- LVS passes with a note that the bumps are read as ideal joints. The 3D solve has them as drawn.

- **Two powers are shown.** *Saturated W* is the most the output gives, with the gain far down: near 0 dB in the 28 GHz example. *W at 3 dB compression* is where the gain is 3 dB under its value at the lowest drive. Judge a design by the second.
- **Above about 20 GHz a wire decides the result.** The 28 GHz example keeps more than nine tenths of its saturated power wired straight to a thin board. In a QFN an earlier tuning of it kept six tenths. Keep RF wires under half a millimetre, or design the die's match with the
  wire in it.
- Use a thinner board at high frequency. 0.168 mm is a good start at 28 GHz; a 50 Ω line on 0.5 mm is as wide as a package's lead pitch.
- **Average** is the supply current at average power. A 25 µm gold wire is taken to carry 0.4 A (assumed); the page says when a supply needs more wires, which you get with a larger pad or a second one.

## Module {#module}

For a laminate module with a driver and a fitted transistor model. The step holds every part of the module: the driver and its match, the splitter, both final stages' input
matches, their drain feeds, the combiner and the output match, in chip parts, laminate lines and bond wires.

- **Design module** moves the values on the module's own simulation, at the edges and the middle of the band, until it meets the efficiency, the peak power and the gain as closely as it can.
  It tunes the main's and the peaking gate voltage with them, and aims half a decibel over the signal's peak, which DPD needs. It takes only line lengths that can be drawn. Allow five to ten minutes.
  It also keeps the output rising with the drive: where the main saturates before the peaking device takes over, the output stands still for a few decibels and DPD cannot correct it. If the report
  lists that, set the peaking gate voltage less negative and design the module again.
  Bias stays where you set it. Give the main device its class AB bias first.
  The first values suit 3.5 GHz and about 80 W of peak power; for another band or power, change them before you start.
- **Module parts** are the values, for you to change. Chip parts keep the series inductance and resistance of their case.
- **Driver Vgs** and **Full drive** set the driver's bias and the most drive the benches use. The driver's gate width is on the *Driver* step.

**Place** then writes the module, its layout and 3D view, and four benches: the drive-up of the line-up, the final stage's alone (from the splitter's input, without the driver's current), the
modulated run and the DPD run. *Review* and *Report* read the module too, with the driver's loadlines. The laminate needs four metals or more, the second a ground; circuitRF has
*Module Laminate 5-Layer (0.4mm)* for it, with its bias routes on the third metal.

The module has 26 pads of 0.4 mm on a 1 mm pitch round one 8 × 4 mm ground pad, numbered counter-clockwise from the upper left, top view. RF comes in on the left and leaves on the right, there between
ground pads, and each die has its own gate and drain pin. Every pin is reached by laminate copper and vias; wires go only from a die to the lands beside it, with room for a 150 µm bonding tool.

A gate resistance of 10 to 20 Ω·mm on the dies steadies both paths for a decibel or two of gain. The peaking device can have its own, *Peaking gate R*: when only that path is unsteady alone, it costs no gain, and a shallower peaking bias gives the peak power back.

The report has a *Cross-section* slide for the driver, the main and the peaking die, cut from the module's 3D view: the die, its wires, every metal of the laminate and the copper bar vias down to the ground pad, with their width, length and pitch.

### Metal density {#density}

Laminate suppliers limit how much of each metal is copper, over the panel and in a small window. The limits are **Density** rules of the module's technology: a minimum, a maximum and the window. **Check Design Rules** reports every place outside them. The report's *Metal density* slide shows each metal as it is drawn, its share of the module, the least and most in a window,
and how many windows are outside the limits. Ground planes are solid; if your supplier wants less copper, add openings to the layout.

The technology that comes with circuitRF has 30 to 85 % in a 2 mm window, as warnings. **These are assumed.** Put your supplier's numbers in the technology's design rules.

## Circuit {#circuit}

**Place** writes the design into the workspace as ordinary cells, all in one folder with the design's **Name**, which every cell's name starts with. If
that folder is there already you are asked once: replace all the cells, or use another name. It writes one cell per block (input, output, combiner, splitter, bias,
each device), the amplifier with each die placed separately, and the benches. With a package, it also writes the
packaged product (dies, capacitors, the package, one wire design seated on the pads, board lines) in schematic, layout
and 3D, and the amplifier and drive-up bench around it. The amplifier reads left to right, a Doherty's main on top and its peaking below. A single path has no splitter or combiner cell.

A bench is driven through the splitter you chose, from one source. Two sources stand at the gates only with *two drives* as the splitter, and in the
Map and optimizer benches, which vary the split and phase. Each drive-up opens on a data display of its own: Pout against Pin in dBm, gain, AM-PM and drain efficiency.

**The 3D view of a packaged product** is ready to run by EM:

- Each die has its gate and drain bond pads on one substrate, with a lumped port per pad, from the top of the flange to the underside of the pad. Capacitor pads have one too.
- The baseband die has two bond pads with a gap between them, one for the blocking capacitor's wires and one for the bias lead's. Each has its own port, so you can add a network of your own,
  such as a resistor, between the two. In the schematic `Rjoin` joins them; the bias current passes through it.
- With more than two drain leads, the main and the peaking device take the outermost two, each beside its own bias lead.
- **3D ports**: *wave* or *wall* ports on the board's edges. Board lines are as wide as the lead's land all the way to the edge, and each port's reference plane is moved in to the
  edge of the board cutout.
- **Bias leads**: *bent* takes their lines and ports out beside the drain, *straight* out of the package's two ends.
- The package's lead inductances are in the solve, so set `L` and `C` to 0 on the schematic's Package when you use the EM result with it.
- A laminate module's own 3D view is only to look at. *Run 3D EM* solves a cell made for it, `…_emmod`.

| Bench | Runs |
|---|---|
| Drive-up | HB over drive at five frequencies across the band |
| Bias sweep | A single path: gain over drive, and two-tone products, at several quiescent currents |
| Device check | Each device's drain voltage, current and load at its current generator |
| Map | A Doherty: HB over drive, peaking gate bias, split and phase at the centre |
| Stability | S-parameters, K and μ, a WSProbe at every die |
| Modulated, DPD | Envelope with an NR source, without and with predistortion |
| Packaged | The packaged amplifier's drive-up |
| Lineup | The driver and the Doherty together |

**Run** runs the chosen bench and lays its answer over the evaluator's (*HB / ev* in each cell of the table). Place also
writes an optimizer setup whose goals are the scoreboard's.

**Update Schematic** changes the placed values the Designer has changed since. A value someone changed in the schematic
is listed as a conflict with both values and kept: **Keep schematic's** or **Use tool's** decides. **Read back** lists the
schematic's values. **Keep in step** pushes changes as you go when no conflict is open (off by default).

**Design board**, for a packaged design, cuts the board around the package: the lines under the leads, the splitter, the combiner, and the bias feeds. It then trims their
lengths in harmonic balance with your transistor model. Run it again after a change to the package, the wires or the gate feed. Once it has run,
the Scoreboard and the efficiency ledger show what the model gives on the board in place of the evaluator's estimate.

**Tune parts**, beside Design board, takes the board from there: it changes the capacitors on the board and in the package, the wire loops, the peaking gate voltage and then the lines together, for peak power, efficiency, gain and stability at once.
It simulates hundreds of trials on the model and takes about 20 minutes. After **Stop**, press it again to use the best so far. Place writes the result. A single path has one gate and one drain to trim, and its gain and phase over drive count, since no second device shapes them.

Design board and Tune parts end with the stability of the whole amplifier between its connectors: a Doherty with the peaking gate in class AB and in class C, a single path with its bias as set, raised and pinched off. Below μ = 1 the Scoreboard shows it as failed.

**What is left to do by hand on a high-power discrete.** The form factor's values and the buttons bring a new design to a board that runs, but often not to one that is stable: a large GaN device
can still show μ below 1 in and just above its band. Tune parts cannot always repair that, and spends its trials on stability instead of efficiency. These settings steady it; after changing them, press **Tune**, **Design board** and
**Tune parts** again:

- **Gate damping:** a short bias feed at each gate, 20 to 30° long, that ends in 2 to 3 Ω. The larger the die, the lower the resistor.
- **Main die** and **Peaking die**: type sizes about 30 % over what the peak power needs. The output network, wires and leads take about 1 dB.
- **Line at gate lead** about 4 mm in place of the widest that fits, and **Die to input capacitor** 2 to 3 mm, which keeps the gate wires clear of the drain's.
- **Peaking Vgs** and **Split, peaking ÷ main**, for the balance between peak power and gain.

If Design board then says that no capacitor match for the input can be drawn, change the input capacitors or the wires at the gates as the message says, then press Tune again.

**Board size.** *Input side, longest* and *Output side, longest* limit how far the board reaches from the package's centre to each edge. At 0 they come from the frequency, the peak power
and the package; type your own to change them. *Input shunt capacitors* says how a long input is shortened: with **as needed**, an input that is too long in lines alone gets one short line
per gate with a chip capacitor to ground at each end. Bends take up what length the phase needs, and where they cannot, one gate's match stands behind a piece of line that delays it. Design board says what each side came to, and warns when one is over.

**Board capacitors.** *ideal* gives the board's chip capacitors no resistance or inductance. *real* gives each the figures of its size, 0.07 Ω and about 0.4 nH for an 0603, and picks the DC blocks and the RF shorts at their
series resonance. Use *real* above about 2 GHz: at 3.5 GHz, 0.4 nH is 9 Ω. A board trimmed with ideal parts and built with real ones can lose the peaking amplifier's drive, and several dB of peak power with it.

**Combiner in the package.** For a leadless package, *Combiner* set to **in the package** joins the two drains before the leads: wires from the main die to a line on a passive die between the two (**Line width**, **Line length**),
and on to the end of the peaking die's drain pad. One drain lead leaves for the board, and one supply feeds both devices. The line's wires are part of the combiner, so their loops move it; Simulate wires takes them at their real inductance.
*Shunt wire loop* sets the peaking die's shunt wire by itself. The board after it is two lines and a DC block.

**Gate DC blocks.** *Main gate DC block* and *Peaking gate DC block* are shorts in band at 0. A small one, 0.5 to 3 pF, takes out the inductance that a leadless package's gate lead shows, and with it a match that no pair of capacitors reaches.
*Output DC block* does the same for the drain lead, whose inductance in 3D is about twice the library's figure. About 1 pF at 3.5 GHz.

**Moving the turn-on.** Change the peaking gate voltage and press Place: the tuned input and the board stay as they are. A less negative voltage turns the peaking device on earlier, which costs efficiency and helps DPD.

**AM-AM max dB** in *Board size* is how far Design board may let the gain fall between its highest and the signal's peak. At 0 only efficiency and peak power count, and a board can come out that needs far more correction than its figures say. 2 dB is a good start.

**Gate feed.** On the board each gate is biased through a quarter-wave line that ends in **Gate feed R** and then its bypass capacitor. The line turns the resistor into a high impedance in
band, and below and above the band it damps the gates, where a T-matched GaN device is least stable. More ohms steady it further and cost gain in band; 2 to 8 Ω is usual. If the
gates draw current at full drive, each ohm also costs a little peak power.

**Report**, on the Scoreboard step, simulates the placed design and writes a design review as a PDF in the workspace: the result against the goals, the package and board in 2D and 3D, each
device's S, Z, μ and μ′ at the package leads, efficiency and gain over drive, stability, wire and trace temperatures, and the spectra if DPD has been run. Two pages give the baseband impedance, as |Z| from 1 MHz to 1 GHz, at each die's drain and gate, with the first resonance of each. Every picture is vector, and
each says what it leaves out. It gives efficiency twice: on one tone at the average power, and averaged over the signal, which is lower.

A **single path**'s report has slides for the target, the load and class, the load line, the output and input networks, power, efficiency, gain and phase over drive and band, stability, temperatures, and the load-pull, 3D EM and linearized results where they were run. Its title and file name say so.

**Report shows**, above *Report*, chooses what is in it. Each has a file of its own.

| Report shows | What you get | File |
| --- | --- | --- |
| *Equation-based Model* | The design on equations: wBond and microstrip components. Nothing about 3D EM. | `… design review, Equation-based Model.pdf` |
| *3D EM-based Model* | The design on its [3D EM](#em3d) result, and how that was solved. | `… design review, 3D EM-based Model.pdf` |
| *Both* | The two side by side: tables with a column for each, curves in one plot, the 3D EM-based Model solid and the Equation-based Model dashed. What is the same stands once. | `… design review, both models.pdf` |

- It is *Equation-based Model* until there is a 3D EM result and *Both* from then on, until you pick one. With [two versions](#versions) of the design, *Equation-based Model* reports the version *Equations*, *3D EM-based Model* the version *3D EM* and *Both* each on the model it was tuned on, with a slide that compares them. It does not matter which one is on the page.
- *3D EM-based Model* and *Both* need a solve of the geometry as it stands. Without one the report is refused, with what to press.
- Every number of *Both* is the one its own report gives. Two drawings that differ are both shown.
- The small mark at the right of a results slide's title says what its numbers stand on. A 3D block has no wire and no line in it any more, so **wire and trace temperatures are from the Equation-based Model** in every report, and so is a module's path cut out by itself.
- DPD and average runs are taken from the design they were run on. Where there is none, the place says so.
- Every result on 3D EM says **which wires it was solved with**: *As drawn*, *Ribbon per wire* or *Ribbon per array*. With ribbons alone the title page says *not confirmed with wires as drawn*. Where both were solved, the results are on the solve with the wires as drawn and the table lists both; a DPD or average run made on the quick one is marked with its own wires.
  Each path's stability uses the solved package between board lines of the Equation-based Model.
- *How it was solved* says what was solved together and where it is cut, one mesh or two and the error that has been seen to leave, how the wires were modelled, whether the design was retuned on 3D EM, and what changed.
- *3D EM solves* is a row for each solve: solver, tetrahedra, unknowns, ports, mesh, sweep, time, memory and the largest singular value. What a result file does not state is left empty: keep the `.cemr` file and the folder that lie beside it.
- **Stability on a quick solve is not confirmed.** From 4 GHz up, ribbons read the coupling between the gate and the drain wires about a fifth low, and each path then looks steadier than it is. The stability slides and the result say so until *Final 3D EM* has solved the wires as drawn.
- *What it is* gives the result of [layout against schematic](lvs.html) for the package and board, or the module and final stage, as placed and saved: errors and warnings by kind.
- **The report runs the placed schematics**, your own edits in them, and changes only the frequencies it asks for. The slide *Run it again* names the bench behind each set of numbers. Open it and press Simulate, or run it with the CLI:
  `circuitrf hb Doherty/Doherty_board_driveup/schematic/Doherty_board_driveup.csch`. The benches sweep the drive to 1.6 times the rated one, so that the peak power is in them.
  Where the signal's peak is over what the amplifier gives, *Run DPD* runs up to 0.1 dB short and asks beyond that: **Run Anyway** holds the peaks there. Without a window, add `--force`.
  **Run DPD**, **Run average** and the comparison after **Run 3D EM** run the placed schematics too.
- **A schematic you edited after Place counts**, saved or not, and so does a cell below it that is open in another tab. The report's title page and *Run it again* say `edited after Place`, and the scoreboard lists the cells. **Place** writes them anew.
- **Press Place** when the report asks for it: the design has changed on the page since, or there is a newer 3D EM result than the one the placed schematics read.
- The same slide lists what a result holds beyond the shipped components: nothing for the Equation-based Model (bond wires are the [wBond](components.md#wbond) component, each array's [Landing](wbond.md#landing) set by Place: *Die or chip* on a die or a capacitor, *Line or lead* on a lead, a line or a laminate), an S-parameter block for each solve for the 3D EM-based Model. Efficiency with the signal and the temperatures are worked out by the Designer from those runs.
- A version **retuned on 3D EM reads worse on the Equation-based Model**, and is meant to.

The result slide judges peak power, efficiency, **Gain goal**, the flange solder, the board's two sides and each path's stability together: green is met, red is missed, and orange is missed by a little, up to
0.5 dB of peak power, 1 point of efficiency or 1 dB of gain.

The *Loadlines and loads at the intrinsic drain* slide shows the main device with the peaking device off, the main device near full power and the peaking device near full power. Each loadline is the channel's own current, without Cds, on IV curves of the same model with its traps held where that drive holds them. Under it, a Smith chart shows the load that current drives at f0, 2f0 and 3f0 over the band, at the same input drive. It needs `.cmodel` transistors for both devices. The peaking device counts as off while its DC current is at most 3 % of its value near full power, and near full power is 0.5 dB below the most power there is.

The *Source impedance at the gates, to the second harmonic* slide shows what each gate pad looks back into, through its wires, the package, the board and the splitter, with the transistors out: at f0 and 2f0 across the band on a Smith chart, with the sweep between them as a thin line. For a gate with a 2nd harmonic capacitor it names where the impedance is lowest, which is where the capacitor shorts it.

The *Phase from the intrinsic drains to the combining node* slide says which Doherty combiner the two output paths make. One path has to turn the phase by an odd number of quarter waves and the other by an even number: 90/0 is the classic one, 90/180 has a half-wave peaking path, and the inverted Doherty has the odd path on the peaking side. The slide names the nearest of these and how many degrees each path is longer or shorter than it, at the band's centre. The S21 phase runs from the intrinsic drain, with Cds, pads, wires, package and board after it, to the combining tee, between the resistive loads found there near full power, with the other path cut. Cds is the one the fundamental meets at that drive. Under it are the voltage and current phases between the same planes from harmonic balance with both paths on. A path far from its type turns the main's load reactive near full power instead of only lowering it. Up to 25° passes without a remark.

The *Digital predistortion* slide states what ACLR is measured over: 20 MHz offset, and 18.36 MHz for the channel and for its neighbour. It also gives the emission outside the channel in dBm/MHz, a power and not a ratio: at the *Offset* from the channel edge (4 MHz, which is 14 MHz from the centre of a 20 MHz carrier) and the highest anywhere beyond the first 1 MHz, against *Limit* (−13 dBm/MHz, the FCC's for these bands). It is at the amplifier's connector, with no filter after it. The settings are in *Emission limit* on the Target step; untick *In the report* to leave it out.

Each path's stability is green when μ and μ′ stay at 1 or above from 10 MHz to twice the band. Where they do not, the report gives the **input loss** that would make the path
unconditionally stable: the matched 50 Ω pad it would need at its input. Under 3 dB is orange, but only if the full Doherty, between the board's connectors, is unconditionally
stable both with the peaking amplifier biased in class AB like the main and in its own class C. Otherwise it is red. The slide **Stability of the full Doherty** shows both bias cases.

Low and flat is what the baseband should be; a sharp peak limits the video bandwidth. Each plot has the impedance with the transistors out, with them in, and as a coaxial probe
at the package lead reads it. The drains also have the voltage over the current of two tones at their difference frequency, and the same from the modulated signal if DPD has been run.

It also holds the drawings the part is built from. **Die attach** shows the package with every die and capacitor numbered, sized and placed from the package's centre, and no wires.
**Wire bonding** shows the same package with only the wires dimensioned, and a side view of each loop. Lists of the dies, the wire groups and every wire follow, then the board's
dimensions, lines and parts. **Drawing units** sets mils, µm or mm; *technology* takes the board technology's own, and every page says which.

The wire groups are named by device, then wire: **M** main, **P** peaking. **G1** runs from the gate lead to the first part it lands on, **G2** from the input capacitor to the die, and **G3** from the die to its 2nd harmonic capacitor.
**D1** runs from the drain to its lead, **D2** is the shunt L, and **D3** the second wires of a T match. **B1** and **B2** are the baseband capacitor's wires and the bias lead's. So MG2 is
the main device's G2. With several dies in a device, `_1`, `_2` follow.

## Load-pull {#loadpull}

What each device could give, against what the design asks of it. Tick **Load-pull** to use it; nothing runs before. **Run** finds the load of most power and the load of most
efficiency, then pulls a grid of loads round them, and draws the design's own load over the contours. Before it runs, the page says about how long it takes.

**Device** is what is pulled: the *Main*, the *Peaking* or both in a Doherty, the *Final* in a single path, or the *Driver* where there is one. It stands alone, with the other device removed.

**Planes** are where the load is put. Every load is the one seen looking away from the device.

- **Die**: at the drain pads, without wires or package. The coupling between the gate and drain wires is not there either, so the device compresses in a slightly different state than in its package.
- **Package**: at the end of the output lead on the board, through the wires, the in-package parts and the package.
- **Connector**: the whole amplifier. This is a map of load mismatch, not a device's load-pull: 50 Ω is what it was designed for.

Each plane has its own row:

- **Grid** is how the loads are spaced. *Impedance* is every R with every X; *Smith* is even in reflection round a centre.
- **Plot** is how the plane is drawn, *As grid* unless you choose. Changing it only redraws.
- **Z0** is the Smith chart's reference.
- **R** and **X** are `start:step:stop` for an impedance grid, as `2:0.5:8`. For a Smith grid R is the radius, 0 to 1, and X the centre, as `5+j*2`. *auto* covers the two best loads and the design's.

Loads with no resistance are left out, and the page says how many.

**Compression** is where every load is read, 3 dB unless you say otherwise. **Harmonic loads** at 2f0 and 3f0 are held while the fundamental moves: as the design presents them, at 50 Ω, or typed.
**Source** is the design's own input match, or matched to the device at the back-off beside it. **Bias** is the design's, or typed; a peaking device can be put in class AB, at the main's gate
voltage, to see what it could do as a main. **Frequencies** is the band's centre, its edges and centre, or a list. **Simulate on** takes the equations or the last 3D EM solve.

The table gives power, efficiency, gain, AM-PM and the input impedance at each best load and at the design's, with the VSWR between them. The chart shows:

- the design's load over the band, at peak power and at back-off;
- a Doherty device's load over drive, as the other device turns on;
- a measured load-pull file, if one was read in *Device Effects*, when its plane, frequency and bias are the ones pulled. Otherwise the page says which differs. Its loads are scaled by gate width.

**Place** adds a bench for each device and plane, as `<name>_pull_main_package`, with the results beside it as a load-pull file (`.spl`) for the Data Display. Running the bench gives the same contours.

## 3D EM {#em3d}

A second simulation of the same amplifier, for more accuracy than line models give: the board, the package and its bond wires are solved in 3D, and the Doherty is simulated again on the
result, beside the one on line models. The line-model simulation stays as it is, and is what the other steps use. It needs a package, a designed board and a 3D solver; the one chosen
in **Settings ▸ Solvers** is used.
[AN-07](../app-notes/an07-tuning-an-amplifier-on-3d-em.html) has the order of tuning that worked, and what to check before it.

1. **Place** the design. Its 3D views are made then, ready to solve.
2. **Run 3D EM.** The solves run one at a time, then the Doherty is simulated on line models and on the 3D result. **Stop** ends it.
3. **Final 3D EM**, when the design is tuned: the numbers to report. Only the package, or the module, is solved again, with every wire as drawn; the boards are kept.
4. **Place** again. It adds `<name>_em`, the schematic on the 3D results, and `<name>_em_driveup`, its bench. The dies, the capacitors in the package and the chip parts are in it as
   components, each on its own port, so you can change one and simulate without solving again.

| Setting | What it does |
|---|---|
| **Solve: One solve** | Board, package and wires as one piece, nothing cut: what to use where the computer has the memory. A 36 by 46 mm board with its leadless package needs more than 10 GB |
| **Solve: Split** | For a computer with less memory: three smaller solves, the package with its wires, the input board and the output board, joined beside the package. Coupling between the two sides of the board, other than through the package, is left out. On a leadless 3.5 GHz package with its output board, against the same in one piece: the loads at the dies moved by a VSWR of 1.04 at the fundamental and up to 1.5 at the second harmonic, the peak power by 0.1 dB, the efficiency by 0.4 points |
| **Mesh at** | The frequency the mesh is sized for, 3 GHz to begin with. Raise it for a finer mesh. Place again after changing it |
| **Wire bonds** | What is solved for them. **Ribbon per array** to begin with, and **As drawn** in a laminate module, whose few short wires need no more memory that way. *Ribbon per array*: the wires of an array as one ribbon, which needs the least memory (EMerge; another solver takes ribbons). **Ribbon per wire**: each as a flat upright ribbon, for more memory. **As drawn**: each wire's own section, a hexagon unless the wire says round; the most memory, for a package with few wires or to check the other two. The table of solves says which one was used. Place again after changing it |

The sweep always runs from 0 Hz to the fifth harmonic of the band's top, whatever the mesh frequency, so that harmonic balance has every harmonic it uses, and the bias a real DC path.

**Two stages.** *Run 3D EM* is the quick solve, for the rounds of tuning; *Final 3D EM* the one to trust. Both are kept, so another pick for *Wire bonds* leaves the final solve valid. With *As drawn* picked the two are the same, and *Final 3D EM* is greyed. What comes after it
(the comparison, *Rematch on 3D*, DPD, the report, the schematic Place adds) stands on the final one until the geometry changes. After a rematch that changes wire loops, the next quick solve
is taken with the difference that the last final one showed, so the next round starts from the better of the two. That difference is dropped when a wire count, a wire's diameter or the package changes.
The final solve's 3D view is `…_drawn`, beside the placed one. The memory it should take is said before it starts: a module with 20 wires took 9 GB; a flanged package with 185 wires took 8 GB and 3 minutes, on one mesh made coarser at the board's metal so that it fits.

**More memory than there is.** Once a mesh is made, and before it is solved, its memory is estimated. Past what the computer has, or past your own limit under *Settings ▸ Solvers*, circuitRF asks: **Use Split** sets *Solve* to *Split*, then Place and run again;
**Run Anyway** solves it whole, on the disk where the memory ends, which can take hours; **Cancel** solves nothing. Without a window the run stops and says so: `circuitrf plugin run … --action runEm --force` runs it anyway, `--set emHow=Split` divides it, and `--memory-limit 12` is a limit of your own, in GB.

**What to look at.** The table has peak power, efficiency at peak and at back-off, and gain, on line models, on the quick solve and on the final one. The **Loads** tab shows what each transistor's channel sees on line models and on the best solve, with the VSWR between them:
1.00 is the same load. The loads say what to change; the efficiency only says that something moved.

**To get the performance back**, press **Rematch on 3D**. First it tunes what changes no copper, on the transistor models with every solve in place: the board's capacitors, the gate capacitors in the package, the peaking gate voltage and
the wire loops at the drains and the gates. It moves the board's lines after that only if the design still falls short of its line-model figures, since other lines are a guess until they are solved. The messages list every part it changed. The loop heights it finds are simulated with the wire model first, so they are heights that can be bonded; the message lists them.
Then **Place** and **Run 3D EM** again. Only what changed is solved: the package for new loops, a half board for new lines, nothing for new capacitors. Repeat if it is still short. It works the same on *One solve* and on *Split*.

Clear **Resize wires** to keep the package as it is: only the board changes then, which solves in seconds. A board alone gets back part of what the package lost, mostly peak power.

**You can change a design after it is tuned and keep what was tuned.** Another wire count or thickness, another input capacitor or gate resistance, or a DC block you type leaves the tuned input and the trimmed board as they were cut: **Place**
draws the change and the message says that they come from other wires or values. From the command line it is one step, for example `--set "wires[1].count=3" --action place`. Another package, die, network or board technology, or a change that moves the load by a VSWR of
more than 1.15, does drop them. When you like what you see on 3D, run **Rematch on 3D**; **Tune on model** and **Design board** start again from the line models.

After a rematch the line models read worse than before it, because the wires and the board now make up for what only 3D sees. Judge the design by the 3D results from then on.

#### Two versions: Equations and 3D EM {#versions}

The first **Rematch on 3D** leaves your design as it is and makes a second version of it, tuned on the solves. **Version**, on the toolbar, chooses which of the two the pages show and *Place*, *Run 3D EM*,
*Run DPD*, *Run average* and *Report* work on. Switching changes no file and is one step of Undo.

- **Each version has a folder of its own**: *Equations* stays in `Doherty`, *3D EM* goes to `Doherty_3D` when you press **Place**, with cells named the same way. Neither refers to the other, so you can open, run, copy or delete either.
- **Each has its own** chip parts, bond wires, board lines and gate voltages, and its own solves, runs and reports.
- **Everything else is one setting for both**: target, devices, package, board, 3D EM settings. Change one that the tuning depends on, and the Designer says which versions to tune again.
- **Build the 3D EM version.** *Equations* is for quick what-if work: built as it is, it would give about its own 3D EM result.
- *Rematch on 3D* goes on with the *3D EM* version from then on. Pressed on *Equations*, it asks before it makes the *3D EM* version anew.
- Clear **Keep equation version** to have the first rematch change the design itself, as one version.

A report that shows *Both* has a slide that compares them: each on equations and on 3D EM, *not run* where it was not, and the parts and dimensions that differ. For all of it, run **Run 3D EM** and *Run DPD* on both. A version that cannot be run
somewhere says why: after a rematch the peak power on equations is often too low for the signal.

You can also change the geometry yourself and go round the same way. Only what changed is solved.

- **Main load too reactive at f0**: the lines act longer or shorter than their models. Change the drain line's length first, then the shunt wires (D2).
- **Load right at f0 and wrong at 2f0**: the drain line's width steps and the combining tee. Lines several millimetres wide are not one-dimensional above about 4 GHz, and this is where line models and 3D differ most.
- **Gain low, loads good**: look at the input side, at the gate wires (G1, G2) and the input resonance.

### A shield over the board {#shield}

A metal cover on side walls keeps the amplifier's field in, and gives its output a way back to its input. Turn on **Shield**, then **Place**.

- **What is drawn.** A ring of copper round the board's edge with a row of vias to the backside ground, walls on the ring, and the cover on the walls. The board grows to take them. Each RF line and supply line runs on to the
  board's edge through an opening of its own, 2 mm high and as wide as the line and three board heights either side, where the ring stops too. In the 3D view the cover is see-through.
- **Height** is inside, from the board's top copper to the cover, 6 mm to begin with. It is `ShieldHeight` in the 3D view, and the walls follow it. Change it here or there: a height changed in the view is taken into the setting.
  Lower than the tallest part with 0.3 mm of room is refused. **Margin** is from the copper and parts to the walls.
- **What is solved.** What a shield adds is a way from the output's lines back to the input's, so both sides of the board are in one solve. *Split* is then two solves: the package under the cover, and the whole board under it. It leaves out what
  the package's wires couple to the board by way of the shield. *One solve* has that too, where the computer has the memory: a 45 by 30 mm board with its leadless package did not fit in 16 GB. The results say **Shield: height 3 mm** wherever they are used.
- **Tune without it.** *Rematch on 3D* works on the solves without a shield. Turn it on again to check the result.
- **Check resonances** solves what the space under the cover resonates at, from half the band's frequency to over its second harmonic, with the solver preferred in **Settings ▸ Solvers**; Palace and EMerge can. The bond wires and
  chip parts are left out, so the RF path is open there; the dies are in as blocks. The table has each resonance, its Q, which side of the package its field is on, and whether it is in the band or at the second harmonic, and the
  **Resonance** tab draws the field of the first one to look at. *A line on the board* has its energy in the board: it is a line left open by the missing wires and chips, and resonates elsewhere in the amplifier. With neither solver it lists an empty box's resonances, as an estimate.

**The cover's height hardly moves its resonances** (**Compare heights** solves them at twice and three times the height). The field stands from floor to cover, and the frequencies follow the length and width. They are lowered a little by the board, more under a low cover. To move one away from the band,
change the board's size (*Margin*), or put a grounded post or wall across the box.

**These are where the resonances are, not whether the amplifier oscillates.** That takes the devices' gain: run *3D EM* with the shield. It ends with the stability of the whole amplifier under it, from 10 MHz to twice the band with the peaking amplifier in class AB and in class C (a single path: as biased, pinched off and with more quiescent current), and says so where μ or μ′ falls below 1; the report on 3D EM has the plots. **Review** runs on equations and does not know the shield. So check the resonances first, then make one solve at the height you mean to build. A resonance between the band and its second harmonic (*chips have gain* in the table) is no safer than one in the band: under a low cover it carries the output back to the input there, 30 dB stronger than an open board does, and an amplifier that is stable without the cover can lose its stability while its power, efficiency and gain in the band stay as they were. What helps is height, which weakens that coupling more than it moves the resonance: a 3.5 GHz leadless amplifier was not stable with a cover 3 mm above the board, and was with one at 6 or 10 mm; its limit lies between 3 and 6 mm. Absorber under the lid damps the resonance.

**A laminate module's** shield stands on the board the module is put on, which is not in this design. It is solved as metal walls and a cover round the module, *Margin* from its edges, standing on the ground it is soldered to: no
ring, vias or openings, and *Height* is from that ground. Its resonances depend on that board, so *Check resonances* is greyed.

**A laminate module** (LGA with a driver) is solved whole, in one run: the metal the parts stand on, the ground under it, the bond wires, and a port at every chip part, die pad and pin. *Solve* and *Resize wires*
are greyed. The table then has the line-up and, below it, the final stage alone. What to know when you tune one for 3D, or have an AI do it:

- **What is solved is smaller than what is drawn.** The upper grounds and the vias between them are one block of copper, open only under the wide output lines; the bias lines between the grounds stay circuit models.
  A six by ten millimetre module with 34 chip parts and three dies has 49 ports, and takes about two minutes and 9 GB.
- **It is solved on two meshes, and the answer is what they give at an element size of zero.** With 0.1 mm of dielectric the error falls in proportion to the elements at the metal's edges: at 0.25 mm the lines still
  read 3.5 % too much capacitance, and at 0.4 mm 7 %. The two together agree with a mesh of 0.1 mm, which would not fit.
- **Do not split it into input and output.** Each half alone is quick, but the coupling left out was worth 0.8 dB of gain.
- **Rematch on 3D tunes the chip parts and the three gate voltages on the solved result**, and nothing is solved again, because the metal has not changed. Then **Place** and **Run 3D EM**. The goal is what the module
  read on its circuit models. The final stage's goal is
  its own, so the driver cannot hide what it lost. It takes about 10 minutes: a few steps by least squares, then a wide search that the parts of such a matching network need, because they trade against each other along a narrow
  valley, then the final stage and the line-up together. The gain at low drive is one of its goals: a main gate close to pinch-off reads well on the efficiency, and cost 5 dB of ACLR after DPD here. The least-squares steps alone stopped 3 points of efficiency short. Press Stop to leave the design as it was.
- **Expect smaller parts than the line models ask for**: every land, via and bend adds a little inductance to ground and capacitance to its neighbours, so shunt capacitors at the splitter and gates come out 5 to 30 % smaller, and
  the series parts to the peaking gate longer.

**Good to know**

- **Leave *Wire bonds* at *Ribbon per array* while you tune a package with many wires.** *As drawn* (*Final 3D EM*) fits 185 wires in 16 GB, but on one mesh, not two taken to an element size of zero, and near the memory's limit. See
  [EM Setup ▸ Wire bonds](em-setup.html#ribbon-wires).
- **Set *Board capacitors* to *real* before the first 3D run**, and press **Design board** again. The solve has the inductance of the board under each chip. A board designed with ideal capacitors has nothing in it to answer that:
  one design lost 7 dB of gain and 45 points of efficiency on 3D.
- **Every part is solved on two meshes, and the answer is what they give at an element size of zero.** The error falls in proportion to the elements at the metal's edges, and lines of a few ohms feel it: on one board, S-parameters that
  agreed within 0.01 still gave back-off efficiencies from 50 to 58 %. If you set up a solve yourself, compare the loads at the dies, not S. See `MeshExtrapolation` in [EM Setup](em-setup.html).
- **The package with its wires is what moves most.** Expect the Doherty to be detuned on the first 3D run: 2 to 3 dB of peak power and gain is common. Most of it is mismatch, not loss.
- **The drain wires come first when efficiency is short.** The drain match inside the package transforms a few ohms with a high Q, so a change of 5 to 10 % in one loop, or in the coupling between the lead wires and the shunt
  capacitor's wires, can double the load the die sees. The board cannot undo that over the whole band; the loops can.
- **Loops have a range**, 0.1 to 2 mm high. If a loop is already at 2 mm and needs to be longer, use fewer wires in that row or move its capacitor further away, then design again.
- **As low as possible (ALAP)**, on the page with the wire arrays, holds the ticked wires at the lowest loop that can be bonded: 0.3 mm in a leadless package, 0.1 mm in a cavity package. Optimize then changes their number of
  wires and the parts around them, not their height, and says so when the inductance is still off. A module has one tick for all its wires. The report and the drawings say ALAP beside the height in mm or mil.
- **Gate and drain wires couple more in 3D** than the wire model says, because the current also runs down through the dies. It costs gain rather than power. Room between the input and the output wires is what lowers it.
- **Nothing is counted twice.** A pad on a die, a chip's own length on the board and the open ends of lines at a joint are in the solve and in the models too. The bench on 3D results takes them off once. If you wire a 3D result up
  yourself, take them off as well: left in, they cost several dB at 3.5 GHz.
- **A package lead is longer than its library figure.** The return current runs down the lead frame and the board and up the vias: about 0.4 nH more a lead on a 0.5 mm board. The gate and output DC blocks take it out.
- **Wires get a mesh region of their own**, four tenths of the loop's height, so the coupling from G2 to D2 is in it. For another size, draw a mesh region over the wires in the package's 3D view.
- **Loss of a wire row**: 3D includes the resistance of the ground return under the wires and of the leads, which the wire model leaves out, so it reads a little higher.
- **Memory follows the mesh, not the sweep.** If the solver says it needs more memory than there is, lower *Mesh at* or set *Solve* to *Split* before anything else. EMerge's iterative solver needs less memory, but with this many ports it is
  too slow to sweep a package. Use it to check a few frequencies on a finer mesh.
- **Do not go below 2 GHz for the mesh.** Lines and pads hold the mesh fine near the metal; what gets coarse is the air and the substrate between them, which the fifth harmonic needs.
- **Close other large programs, and do not build or simulate beside a solve.** circuitRF stops a solver that reaches this computer's memory, and nothing is written then.
- **Set `L` and `C` to 0 on the schematic's Package** if you wire a 3D result up yourself: the leads are already in it. The `_em` schematic has no Package part, so there is nothing to set. Set the S-parameter block's `InterpDomain` to `RI` too: between 0 Hz and the first frequency solved, magnitude and phase do not interpolate well, and the bias network and any
  modulated signal live there.
- **A 3D view or a layout edited by hand** is solved as it stands, its mesh settings too, and the table says *solved, edited*. That goes for every cell under the view: change a line inside the package and the old result reads *changed, solve again*. The solver
  reads files, so with edits not yet saved *Run 3D EM* asks first: **Save**, **Use Saved** or **Cancel**. In *Split* the two board halves are layouts of their own, so edit those. A port taken out of the view that the bench needs is named, and nothing is solved. *Rematch on 3D* works on the design as placed, so not on an edited view: Place would write over the edits. Mesh, solver and sweep settings changed by hand are no such edit (*solved, mesh set by hand*), if *Run 3D EM* was pressed once before them.
- **"GMSH produced an inconsistent mesh"**: the mesher fell over closely spaced wires. Change *Mesh at* by a few tenths of a GHz, Place and run again; the result does not depend on it noticeably.
- **One solve that does not fit your memory**: raise *Edge refinement* in the 3D view's setup (0.21 solved a whole board and package in 8 GB); *Mesh at* hardly changes it. Coarser reads less accurately. Place sets the mesh back.
- **Place writes the design's own drawings again**, over your edits. It asks before it replaces a placed design, and does not while one of its files is open or has unsaved changes.

## Review {#review}

A look at the design before the report, in about half a minute. **Simulate** runs the packaged design on its board and lists each result against its goal, green, yellow, orange or red.
**Report** uses the same runs, so the numbers are the same, and what was simulated here is not simulated again while the window stays open. After a change to the design the colours and
plots go, and the page says to simulate again.

| Row | What it says |
|---|---|
| **Combiner** | A Doherty: which Doherty type the two output paths make: quarter turns from each intrinsic drain to the combining node, main then peaking. A classic one is 90/0 |
| **Main, Peaking phase to node** | S21's phase at the centre of the band, Cds included, and how far it is from that type. Green within 15°, yellow within 25°, orange within 45° |
| **f0 load** | What each channel drives, without Cds. It should be close to real: green while its angle is under 25° |
| **2f0 load** | It should be reactive, so that the second harmonic carries no power away |
| **Gate source, 2f0** | What each gate pad looks back into at the second harmonic, transistors out |
| **2nd harmonic short at** | Where that impedance is lowest, with a 2nd harmonic capacitor at the gate |
| **Each path's stability** | The loss at the input that would make every path unconditionally stable on the board. It has a colour when the path stability check is on |
| **Full Doherty** | The lowest μ or μ′ from 10 MHz to twice the band, with the peaking amplifier in class AB and in class C |
| **Baseband peak** | The first resonance each drain sees, transistors out |

The **Review** tab beside it has:

- **PCB**: the board as it was placed. Pan, zoom and switch layers off; right-click for **Copy** and **Export…** (SVG, PDF, PNG), which take what is on screen. Place again after a change to see it here.
- **Loads**: the f0, 2f0 and 3f0 loads across the band, for the main with the peaking amplifier off, and for both near full power.
- **Driver**: a module's driver, its loadline and its loads with the final stage backed off and at full power. The driver works into the final's input, so its load moves too.
- **Gate source, 2f0**: each gate's source impedance at f0 and 2f0 on a Smith chart, looking back from the gate pad, and its values.
- **Combiner phase**, **Stability** and **Baseband**: the curves behind the rows.

The simulated loadlines are drawn on the **Load lines** tab, on the transistors' IV curves, over the ideal line at the Drive slider.

## Linearized {#linearized}

The efficiency an amplifier is bought on, at four levels:

| Level | What it is |
|---|---|
| **L1** | The signal on the CW efficiency curve: Σ weight · Pout / Σ weight · Pdc over the signal's power distribution |
| **L2** | A perfect linearizer with the peak clipped where it passes P3dB; the clip is judged against the ACLR and EVM limits with the clipping table |
| **L3** | The placed circuit in Envelope, without DPD |
| **L4** | The same with DPD (**Run DPD**: DVR by default, or memory polynomial, generalised, memoryless; 1 to 3 iterations; **Learning** ILA, or DLA when ACLR gets worse from run to run) |

L1 and L2 are given at the specified average and at the highest average that meets the limits. L3 and L4 run at the
centre frequency and the specified average, and take minutes. With a board, **Run DPD** runs on it at the low, middle and high
frequencies: minutes for each frequency with a 20 or 100 MHz carrier. Run it once with each **NR carrier** you need: the report keeps the last run of every carrier width of the same design and
gives each its own slides and results.

**Simulate on**, among the DPD settings, runs *Run DPD* and *Run average* on *Equations* or on the *3D EM* result. Both are kept, and each knows what it ran on: a report takes the runs made on what it shows,
and no others. A new solve needs a new run.

**NR carrier**, on the Target step, is the channel the envelope and DPD benches play, 20 to 100 MHz, with 30 kHz subcarriers. The ACLR offset, the emission and the baseband
impedance follow it. **Run average** plays the same signal without a predistorter, in minutes, and gives what an amplifier is first measured for: average power, efficiency, gain, the average supply current of each device, the peak it reaches and the ACLR as it is.
The report sets it beside the one-tone power sweep averaged over the same signal. A wide carrier needs its symbols: 100 MHz takes several times as long as 20 MHz for the same accuracy. **PAPR after CFR** is the crest the signal is clipped to before the predistorter.

## Explain: the working behind each number {#explain}

The **Explain** tab lists each number with its formula, the values in it, what it assumes and the device level. Every
row can be reproduced by hand from these definitions.

**Symbols.** Pavg average output power; OBO the back-off in dB, Λ = 10^(OBO/10); ν the peaking drain swing over the main's (each supply less the knee);
α the peaking peak fundamental current over the main's; βB the drive at which the peaking device turns on, as a fraction
of full drive; θ the lag of the peaking current behind the main's at peak.

**Step 1.**

| Quantity | Working |
|---|---|
| Peak power | Ppk = Pavg · 10^(OBO/10). Peak is P3dB, where the density was rated |
| Effective swing | V = √(2 · W/mm · Ropt·mm). 48 V GaN: √(2 · 10 · 80) = 40.0 V |
| Effective knee | supply − swing: 48 − 40 = 8.0 V. It includes the rating's compression and loss |
| Peak current, class B | 2 · V / Ropt·mm = 1.00 A/mm |
| Current ratio α | the typed ratio; the classic one is √Λ − 1 with equal supplies, else (√Λ − 1)/ν. At 8 dB: Λ = 6.31, α = 1.51 |
| Periphery at the rating | Ppk / (W/mm) |
| Main device | Ppk · ν / ((1 + αν) · W/mm); peaking is α times it |
| Main Ropt | Ropt·mm / (main mm · ν) |
| Main load at back-off | Ropt / βB |
| Combining-node load | V² / (2 Ppk), with the peaking device straight on the node; its ratio to 50 Ω is what the matching sections transform |
| Ledger rows | each row's periphery is the previous one · 10^(dB/10), the row's loss in dB |
| Periphery range | total · exp(±z·σ), σ = √(σ_density² + σ_loss² + σ_rolloff²), z for the confidence (normal, independent spreads) |
| Heat at average power | Σ signal weight · (Pdc − Pout) per device, with the knee and the output loss |
| Peak allowance | read from the clipping table at the signal's PAPR: how far past P3dB the peak may go and still meet ACLR |

**Step 2** (the two-way family; lossless network, real loads at peak, full main swing at the break point and at peak):

```
βB      = (1 + αν) / Λ
sin²θ   = βB (1 + αν − βB) / (1 − βB²)          a solution exists when αν ≤ 1/βB − 1

Z11     = 1/βB
Z12     = (1 − 1/βB) e^{jθ} / α
Z22     = ν/α + (1/βB − 1) e^{j2θ} / α²          over the main's Ropt, at the two current generators

gain step = 10·log10[βB (1 + αν)]  dB
```

With αν above √Λ − 1, Λ is (1 + αν)² instead: the efficiency peak sits at 20·log10(1 + αν) dB.

At αν = 1/βB − 1, θ = 90° and this is the classic quarter-wave inverter with a flat gain. Below it, less peaking current
gives the same back-off at the cost of gain compression. At 8 dB, classic: α = 1.51, βB = 0.40, θ = 90°, 64.0 % at the
dip with ideal devices.

| Quantity | Working |
|---|---|
| Efficiency at the dip | Pout / Pdc at Ppk/Λ at the centre frequency |
| Worst in the bands | the lowest efficiency at the back-off output power over every stated band (rule 5) |
| Worst average | Σ signal weight · Pout / Σ weight · Pdc at the specified average, worst frequency |
| Bandwidth | the contiguous band around the centre where both the efficiency floor and the peak tolerance hold |
| Roll-off for the ledger | how far the worst in-band peak falls below the specified peak, in dB |
| Periphery vs classic | ν(1 + α) / (1 + α_classic) |

**Driver.** Its average power is Pavg / G · 10^(interstage dB/10), with G the final stage's gain; lineup efficiency is
Pavg / (Pavg/η_final + P_driver/η_driver).

## What is not built yet {#limits}

- **Three-way designs** run in Target and Architecture only. Device Effects, Output Assembly and Circuit show the two-way twin, marked as such.
- **Linearized efficiency is not swept in power**: L2 to L4 are at the specified average (and L2 at the highest average
  meeting the limits), so the curve of linearized ACLR against efficiency is not drawn. Two-input DPD is not built.
- **A single path takes packages with one gate and one drain lead.** Those with four or six leads are left out: joining the leads on the board is not drawn.
- **A packaged design is limited by the wires the package can hold.** Simulate wires says what each array reaches; the
  [example](../examples/index.html#ex-doherty-packaged) gives about 127 W at the band centre where the evaluator, with the network's own
  values, says 540 W.
- **Packaged, the evaluator and HB disagree at some drives** (up to twice apart in output power): the coupling between
  each die's gate and drain inside the package is not in the evaluator.
- **The Designer's own runs (Design input, Run) simulate a copy of the circuit**, on the workspace's default technology.
  Run simulates the Designer's own wires; the placed cells carry the wires as the layout seats them, so the two read
  close to, not exactly, the same power.
- **A die has the final stage only.** A driver, and a splitter in another technology, are not on it. A three-way Doherty gets no die.
- **A die's matches are tuned at the band, not at its harmonics.** The peak power of a Doherty on solved metal came out 0.5 to 1.5 dB under the design.
- **A moulded package's compound is not in the die's own EM**, which has air over the die. It is in the mount's 3D EM, around the wires.
- **A die face down has no board in its own EM.** The board's ground over its lines, and the heat's effect on its transistors, are not in the results.
- **The report does not cover a die.** Its results are on its own pages.
- **A module's arrangement is fixed.** *Module* moves the values, not the places of the parts, and its lines are model lines: check couplings between neighbours with an EM run.
- **A combiner inside a flanged package is not designed.** In a leadless one it is one line between the two dies; its line and wires are typed, not searched.
- A value kept from the schematic is pinned, not taken back into the design's inputs.

## Common pitfalls {#pitfalls}

For anyone, or any agent, setting up the runs by hand.

**Files**

- **Run a netlist from inside its workspace.** A `.cnl` copied elsewhere does not find the board technology and runs on the default board (1.6 mm, Er 4.4) without an error. Check with
  `circuitrf explain <file>`.
- **Replace a parameter, do not add it twice**, and check its spelling. An unknown name on a part is ignored.

**Efficiency: four numbers that are all right**

| Number | What it is |
|---|---|
| One tone at the average power | One drive level of the sweep. The highest |
| Over the signal | The one-tone sweep averaged over a clipped Rayleigh envelope. The lowest |
| Envelope | The modulated signal itself, with the traps followed in time |
| Worst across the band | Any of these at its worst frequency, usually an edge |

- Compare them at one frequency, one average power and one peak to average ratio. The amplifier compresses the peaks, so the output's ratio is less than the input's.
- An envelope run usually keeps 3 harmonics and a sweep 5 or more. That alone can move drain efficiency by a point.

**Gain and stability**

- **Gain at the average is the main device's path gain less the split** (3 dB at 1:1), less the board and the mismatch. If it is low, read the main device's own gain at the package first.
- **Check the die model.** Cgd should fall as drain voltage rises and Cgs should rise as the channel turns on. A fit that does the opposite loses several dB.
- **The peaking gate bias trades gain for efficiency.** Biased further off, the peaking device comes on later: a point or two more efficiency, two or three dB less gain at the average. *Gain, at least* tells Tune
  how much gain to hold.
- **Give the peaking device its share of the drive.** A split near the ratio of the peripheries flattens AM-AM. The main device's gain falls by what the split takes from it.
- **G2 and the input capacitor place the input resonance; D2 places the output one** (*Output resonance*). Aim for the input resonance above the band and the output one about 100 MHz below it, looking into the package at the edge of the board's
  cut-out **with the other port in its real load**. With 50 Ω on the drain, as the Designer reads it, a good input resonance can show in the band or 100 MHz below. An input resonance below the band in its real load
  leaves a few ohms at the gate lead, which no short match reaches, and spreads the phase between the paths most with tolerance.
- **The same input resonance can be good or bad.** Reached with a smaller input capacitor and a longer G2 it is steadier than with a larger capacitor and a short G2. Start near 20 to 35 pF (30 to 50 pF for a larger
  peaking device) and go lower if the input loss needed or the gate's impedance asks for it. *Keep input capacitors* makes Tune leave them alone.
- **Keep the gate feed's resistor near 2 Ω.** At high drive the gate rectifies, and its current through this resistor pulls the bias down. At 10 Ω one main device went from −3.4 V to −5.1 V, the amplifier jumped
  between two states near its peak, and harmonic balance stopped converging there. At 2 Ω it is smooth, with 0.8 dB more peak power.
- **Keep G1 away from the drain wires.** The coupling from G1 to the drain wires is the feedback that makes a packaged device unstable just above the band, and no matching removes it. Widen *Die to input capacitor*
  so the capacitor sits near the gate lead and G1 is short, and lower *G1 loop over lead* and *D1 loop over lead* as far as bonding allows. Add gate R after that, not before.
- **Taller G2 loops lower the input loss a path needs to be unconditionally stable**, and can raise its gain. Try *G2 / IPD L* before adding resistors: it changes the most for the least. Make the input capacitor smaller as G2 grows, or the resonance
  drops below the band. The mutual between
  G2 and D2 counts too, at a few pH; it is in the wire model, so simulate the wires after changing a loop.
- **That input loss depends on the output's loss.** A tenth of a dB more loss at the output can halve it, so read it again after an EM run of the board.
- **μ below 1 is a warning, not an oscillation.** The report also gives the VSWR both ports can see at once, at any phase, before the amplifier can oscillate. Judge the design by that number.
- **Each path is also judged by itself on the board.** The report's *Stability of each path on the board* slide gives μ and μ′ at the main's class AB bias, from the first 50 Ω line at each input. The main ends at the 50 Ω output line, the peaking path where it joins the main:
  the main with the peaking path disconnected, the main with it connected and off, and the peaking path with the main disconnected. A path can be below 1 there while the whole amplifier still stands a high VSWR.
- **A shorter input changes stability above the band.** Read the VSWR both ports stand at once again after shortening it. A few ohms in series with the main input give some of it back, for a few tenths of a dB of gain.
- **Run LVS on the placed board after Design board.** The simulation reads the schematic, so it does not see two lines that touch in the layout.
- **Press Design board again if the peak or the efficiency is a little short.** On an unchanged design it goes on from the lines it left, unless they no longer fit the board. It takes several minutes each time.
- **Run Design board and DPD again after changing the size limits.** Both answers belong to the old input.
- **Judge stability at the board's connectors**, not only at the package leads: the combiner and the splitter bring reactances the 50 Ω picture of one device does not have.
- **Do not chase the output resonance with a longer D2.** It moves the blocking capacitor out, D1 has to reach over it, and its extra inductance costs efficiency and peak power.
- **Keep G1 and D1 low.** They couple across the die, and the coupling costs gain.
- **A lossless match does not change K.** If μ stays below 1, add gate R.
- **μ above 1 in band is not enough.** Read it from a few hundred MHz to twice the band, one device at a time, at the package leads.

**Temperature and traps**

- `Heat=0` turns self-heating off and holds each die at a temperature you give. The benches do this, so it has to be the hot die's temperature, not the room's.
- **Die temperature from** (**Devices**, under *Model*):
  - **Own heat**: each die as hot as its own heat makes it at the average power, down through the layers of its package to *Heat sink °C*. That is the temperature below the flange's solder, at the underside of the board for a leadless
    package, or at a laminate module's ground pad. *Find temperatures* simulates the heat, works out the temperatures and repeats until they stay within 2 °C (four rounds at most). Tune, *Design board*, *Design module* and *Rematch* do it at their end. After *Run 3D EM* press it to have them on the solved design.
    Before the first simulation the heat is an estimate.
  - **Typed**: your values for main, peaking and, in a line-up, driver.
- Under a leadless package's pad the heat goes down the plated holes as drawn, or a **copper coin**. Under a module's dies it goes down the copper bars as drawn. Assumed: 20 µm of die attach at 57 W/(m·K), a 0.508 mm lead frame at 320 W/(m·K), 25 µm of
  copper on the holes' walls, and the solder of *Flange solder*.
- A transistor model's temperature law ends somewhere: the page names a die that is past it. The placed benches hold the temperatures as `Tmain`, `Tpeak` and `Tdriver`, or as the one `temp` where all are the same.
- **The heat sink's temperature is not the solder's.** *Heat sink °C* is that of a flat plane *Depth* below the solder. The hottest point of the solder between the package's flange and the heat sink has to
  stay under *Max solder °C*. The table gives both ways round: the solder with the heat sink hot, and how hot the heat sink may be. Every value is a setting: solder thickness and conductivity (lower it for voids), the depth and the metal.
- The table's heat is an estimate made before anything is simulated. The report's *Solder joint temperature* slide takes each die's heat from harmonic balance, over the signal, and lists an open item
  where the solder or a die is over its limit (*Max solder °C*, *Max die °C*). A die more than 25 °C from the temperature it was simulated at is also shown on the *Requirements and result* slide: set *Die temperature from* to
  **Own heat** and simulate again.
- These are equations: steady heat flow through die, flange, solder and heat sink, with the heat even over each die. A gate finger's own peak is higher. For that, or for a heat sink that is not a flat block, use a
  [thermal setup](em-3d.html) of a 3D view.
- The board's traces heat up from the board's own temperature, just above the heat sink's, not from the dies'.
- Traps are on unless the part says `DrainLag=no` or `GateLag=no`. Their release can take milliseconds, far longer than the signal you simulate.
- Two-tone harmonic balance with traps on may not converge. Use the envelope, or turn the traps off for that run and say so.
- Wire and trace temperatures are equations, not a 3D thermal solve. They come from the circuit's currents and do not change the circuit.

**DPD**

- **Try 20 to 50 µs before the full record.** The log shows *retaken* steps and the time left. A run that retakes most of its steps will not get better by waiting.
- **If ILA runs away, take DLA.** On one design's 3D result ILA went from -29 to -11 dBc in the first iteration, because its drive ran past what the amplifier can take; DLA reached -58 dBc on the same signal, in three.
- **Choose the peaking bias with a DPD run.** A deeper class C bias can win efficiency on the one-tone sweep and lose the linearity. On one design 0.5 V deeper gave one point more, and DPD then stopped at -52 dBc where it had reached -62.
- **DVR first, two iterations.** Traps and a Doherty's turn-on bend the gain where a low-order polynomial cannot follow. One iteration leaves part of the correction undone.
- **If the ACLR gets worse from run to run with a wide carrier**, soften the turn-on: more damping at the main gate, or an earlier peaking gate.
- **Leave room at the peak.** DPD can only raise a peak the amplifier still has power for. If the peaks sit at saturation, use more crest factor reduction or less average power.
- **"Envelope segments disagree at their seams"** means the segments started with different memory. Give a longer `Warmup`, or run fewer segments.

**Baseband impedance**

- Drive the drain with a current and read the voltage. At the gate, with RF drive on, voltage over current is not the network's impedance; use the small-signal probe.

## The same thing from the command line {#headless}

Every step runs headless through [`circuitrf plugin run`](plugins.html#cli) with the same inputs and results; a button is
`--action`, Place is `--place`:

```
circuitrf plugin run circuitrf.pa-designer --set package=CER-780S-4-2 --save-as amp.cpa
circuitrf plugin run circuitrf.pa-designer --set "amplifier=Single path" --set package=CER-780S-2 --save-as classab.cpa
circuitrf plugin run amp.cpa --action physical --workspace .
circuitrf plugin run amp.cpa --action designInput --workspace .
circuitrf plugin run amp.cpa --action board --workspace .
circuitrf plugin run amp.cpa --place .
circuitrf plugin run amp.cpa --action pull --set pullOn=true --workspace .
circuitrf plugin run amp.cpa --action report --workspace .
circuitrf plugin run amp.cpa --action report --workspace . --set reportOn=Both
circuitrf hb Doherty_pkg_driveup/schematic/Doherty_pkg_driveup.csch
```

A table cell is `--set "wires[1].count=24"` (rows count from 1). `--set version="3D EM"` works on that [version](#versions).
