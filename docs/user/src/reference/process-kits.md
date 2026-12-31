---
title: Process Kits
slug: reference/process-kits.html
doc-kind: Reference Guide
breadcrumb: Docs > Reference > Process Kits
lede: A semiconductor process described in a technology file, built from the foundry's own documents and measurements - where each value came from, what the documents state about it, the rules that cannot be checked yet, and the devices with their fitted models, and the foundry's compiled model beside them as a native part - with the method step by step and the traps on the way.
keywords: process kit, PDK, family, scaling, unit width, model scale, FET layout, airbridge, substrate via, Artwork, foundry, design manual, model handbook, technology, .ctech, Sources, Stated, UncheckedRules, Devices, capacitance density, sheet resistance, design rules, DRC, MaxWidth, MinLength, MaxLength, MaxEnclosure, fixed rule, unchecked rules, LVS, fingers, unit gate width, transistor, pHEMT, HEMT, FET, fitting, measurement data, explain --sources, check, agent, MCP, accuracy, size law, extrinsic network, switch, leakage, native part, native model, compiled model, worker, centry_worker, ExtDevice, model compare
---

<nav class="toc">
<h2>On this page</h2>
<ol>
<li><a href="#what">What a process kit is</a></li>
<li><a href="#fields">The four process fields</a></li>
<li><a href="#method">The method</a></li>
<li><a href="#native">Native parts: the foundry's compiled model</a></li>
<li><a href="#netlist-models">Native parts: models delivered as readable text</a></li>
<li><a href="#accuracy">Making a kit accurate at every size</a></li>
<li><a href="#rules">Design rules from a manual</a></li>
<li><a href="#families">Transistor families and their layout</a></li>
<li><a href="#traps">Traps</a></li>
</ol>
</nav>

<h2 id="what">What a process kit is</h2>

To a designer a process kit is a PDK: it is added to a workspace and placed from the Library palette in
exactly the same way. The difference is that you build it, from the foundry's documents, instead of
receiving it. [Kits and Libraries](kits-and-libraries.html) compares it with a PDK and a vendor part
library, and says how to add any of them.

A process kit is a folder holding one technology file (`.ctech`) that describes a semiconductor process
completely, the transistor models fitted for it (`.cmodel`, in `models/`), the Model Composer documents
that produced them (`.cmc`, in `fits/`), and each device published as a part (in `Devices/`). It is built from what a foundry gives its customers: the design manual, the
model handbook, the readable text files in its tool kits, and the measurement data. Nothing the foundry
encrypts or compiles goes into the technology or a fitted model.

A kit may also carry the foundry's own compiled nonlinear model of a device, as a [native part](#native)
beside the fitted one (in `Native/`). circuitRF runs that library unmodified in a separate worker process; a
designer chooses either part for each device.

A kit is built from licensed documents and stays with the licensee. Each user builds their own from
their own copy.

The technology file is an ordinary `.ctech` (`reference technology` lists every field). The MMIC
passives - MIMCAP, TFR, SPIRAL, OCTSPIRAL, AIRBRIDGE - and every EM engine read it as they read any
technology, so a correct stackup is all they need.

<h2 id="fields">The four process fields</h2>

Four optional fields make a technology a process description. A technology without them reads and saves
exactly as before.

| Field | What it holds | Checked by `check` |
|---|---|---|
| `Sources` | Where each value came from: a value's path, and the document, page and table it was read from | Every path names a value |
| `Stated` | Values a document states that circuitRF can also derive: a capacitance density, a sheet resistance, a thickness | The derived value agrees within the tolerance |
| `UncheckedRules` | Design rules no DRC rule kind expresses, kept as text with a reason | The reason is known; the layers exist |
| `Devices` | The transistors and diodes: terminals, parameters with validated ranges, validated sizes, the model, the measurements behind it | Ranges are consistent; the model exists, loads and has the declared terminals; the kit offers the generator `Layout` names |
| `PartLayouts` | circuitRF's own parts the process draws with its own cells: a part's generator id (`MIMCAP`, `TFR`, `VIAGND`, ...) and the generator that replaces it. `"ComposedFET": "FET"` draws any placed `.cmodel` as the technology's first transistor with `Artwork` | Each key is a built-in part or `ComposedFET`; the kit offers the generator |

**A path** names properties by their JSON names, separated by dots, and selects a list element by its
`Name` in brackets - never by its position, so reordering a list does not move a source onto a different
value:

```
Stackup.Layers[SiN].ThicknessDbu
DrcRules[M1.W.1].ValueDbu
Materials[GaAs].Epsr
Devices[FET-A].Parameters[NOF].Max
```

A path that stops at an element (`Materials[GaAs]`) sources everything in it.

**Stated values** are how a rounded or mistyped value is caught. For a capacitor dielectric the
technology gives ε₀·εr/t; for a metal it gives 1/(σ·t). When the document's figure and the
technology's differ by more than the tolerance (2 % for capacitance density, 10 % for sheet resistance,
1 % for thickness, unless the entry sets its own), `check` warns with both numbers and the fields the
derived one came from. It is a warning, not an error, so the file still opens while you decide which
document to believe; record the decision in `Sources`.

```json
"Stated": [
  { "Name": "MIM density", "Quantity": "CapacitanceDensity", "Of": "SiN",
    "Value": 600, "Unit": "pF/mm2" }
]
```

**Unchecked rules** carry a reason: `NoRuleKind` (a measurement no DRC rule kind makes), `Conditional`
(applies only with an option), `Prose` (a requirement in words - often one a device's layout generator
enforces by construction) or `NotGeometric` (electrical or assembly guidance). A DRC run never reads as
clean on a rule it did not check.

**Devices** have a `Kind` - `Fet`, `SwitchFet`, `Diode` or `Passive` (one of the process's own passives,
[drawn by its cell](#kit-passives)) - and parameters with `Min`, `Max` and an
optional `Step` (2 for an even finger count). A model path and measurement paths are relative to the
`.ctech`'s folder, or absolute; measurement data is referenced, never copied.

`check <file.ctech>` ends with a one-line account: how many design rules are checked and how many are
not, how many devices have a model, and how many process values have a source.
`explain <file.ctech> --sources` lists every process value with its source, then every value without
one - the list of what is still to do.

<h2 id="method">The method</h2>

The order to work in, whether the work is done by a person or by an agent driving circuitRF's MCP server. Each
step names the tool calls that do it (the MCP spelling; the command line takes the same nouns), what their
output says when the step is done, and the traps that belong to it. Nothing here writes the `.ctech`: write
it with your own file tools and let `check` read it after every change.

<h3 id="step-1">1. Inventory the delivery</h3>

List what was delivered and sort it three ways:

- **Markings first**: read each document's cover and footer before its content. Export-control or distribution markings
  can rule out handing it to a tool or a service. Stop and ask the kit's owner about any that are marked.
- **Documents**: the design manual (layer table, thicknesses, sheet resistances, capacitance density,
  design-rule tables), the model handbook (device list, instance parameters, validated sizes, fit plots), and
  any technology summary.
- **Readable tool-kit files**: plain text a tool kit carries - a substrate stack file, a layer tech file, a
  DRC deck, an LVS deck, a device-list text file; the netlists that place each device, with the parameter
  formulas behind its symbol (where a [native part](#native-network) finds the network around its core); and
  the routines that draw the kit's cells, with any stored cell layouts (what the devices are
  [drawn with](#kit-cells)).
- **Measurement files**: DC-IV, multi-bias S-parameters, loadpull and power sweeps, intermodulation, noise.

Encrypted model libraries, encrypted layout-generator code, binary layout databases and compiled model
libraries are not used to build the kit. None of them is decrypted, and none feeds the technology or a fit:
their formats are private to one tool and one kit version, and their licence covers that tool. A compiled model
library you are licensed to run can still be offered, unmodified, as a [native part](#native).

| Tools | Done when |
|---|---|
| `find path=<delivery>` for the folders; your own file reading for documents and text; `reference model-data` for the measurement formats circuitRF reads; `model noun=import … dryRun=true` to see whether one measurement file reads, and as what | Every file is in one of the three lists or named as not used, every document inside a measurement archive has been read (its notes say where each kind of data was measured, with what pads and at what quiescent current), and each device in the handbook has the measurement files that belong to it |

[Traps for this step](#traps-1).

<h3 id="step-2">2. Create the kit</h3>

| Tools | Done when |
|---|---|
| `reference technologies` for a starting technology close to the process (same substrate, metal count); `create what=processKit path=<folder> name=<process> from=<technology>` (File ▸ New ▸ Process Kit…) | The call lists the paths it created: `<process>.ctech`, `models/`, `fits/` |

The folder must be empty or not exist. The technology starts as a copy of the one named, renamed to the
process; everything after this step replaces what it inherited.

Start from a technology `reference technologies` lists as shipped. One listed from another kit on the same machine
belongs to that kit's licence.

<h3 id="step-3">3. Layers, stackup, materials and films</h3>

From the manual's layer table: each drawing layer's name and its stream number (`Key`). From the manual and
the handbook: substrate, dielectric films, metals, vias, resistive films, their materials. Source each value
as it is written (`Sources`), with the document, page and table.

| Tools | Done when |
|---|---|
| `reference technology` for every field; `reference materials` for the material fields; `check path=<kit>/<process>.ctech` after each edit | `check` reports no errors, and the summary line counts the layers' and stackup's values as sourced |

[Traps for this step](#traps-3).

<h3 id="step-4">4. Cross-check</h3>

Compare every value that also appears in a readable tool-kit file (a stack file restates thicknesses and
permittivities with more digits). Add each derived figure the manual states - a capacitance density, a
metal's sheet resistance - as a `Stated` entry.

| Tools | Done when |
|---|---|
| `check path=<kit>/<process>.ctech` | No `tech.process.stated-disagrees` or `tech.process.stated-unresolved` warning is left that `Sources` does not explain |

A disagreement is a finding: decide which document to believe and record why in that value's `Sources`
entry. Never pick silently. [Traps for this step](#traps-4).

<h3 id="step-5">5. Design rules and LVS devices</h3>

Each rule row becomes a `DrcRule`, a `MustBeEmpty` rule on a derived region, or an `UncheckedRules` entry
with its reason: [Design rules from a manual](#rules) has the mapping. Then draw a small layout per rule
kind that breaks it once, and run it: a rule that catches nothing is written wrong. Add the process's
transistors and diodes to `DeviceRules` so `lvs` reads them out of hand-drawn artwork.

| Tools | Done when |
|---|---|
| `reference technology` (the rule kinds and the layer-expression grammar); `create what=workspace path=<scratch> name=drc processKit=<kit>` and your own writing of a `.clay` per rule (`reference layout`); `check path=<scratch .clay>` runs DRC on it; `lvs path=<cell> recognize=true` | Every rule number is in `DrcRules` or `UncheckedRules`; each test layout reports its rule once; `check` on the technology ends with *"N design rules checked, M NOT checked (…)"* and M is the count you expect |

[Traps for this step](#traps-5).

<h3 id="step-6">6. Check and source</h3>

| Tools | Done when |
|---|---|
| `check path=<kit>/<process>.ctech`; `explain path=<kit>/<process>.ctech sources=true` | `check` exits with no errors; every warning left is one you can explain; `explain` lists nothing important under the values with no source |

The summary line `check` ends with - *"Process: … ; D devices, K with a model, L with a layout; S of V process values have a
source"* - is the progress meter for the whole kit.

<h3 id="step-7">7. Devices</h3>

Declare each device from the handbook in `Devices`: kind, terminals, parameters with their validated ranges
(`Min`, `Max`, `Step`), validated sizes, and the measurement files behind it. Then fit each, one size at a
time. The measurements import as delivered: multi-bias DC and S-parameter files in MDIF (`.mdf`, `.mdif`),
Touchstone sets, and scalar loadpull power sweeps (`.sat`, one file per load, a folder as a set of loads).
Keep the `.cmc` in `fits/` and export the model to `models/`.

Skip the fit for a device whose model is delivered as readable text (equations, a netlist, parameter tables): write it
as a [netlist part](#netlist-models).

1. `model noun=new path=fits/fet.cmc kind=active network=classic-shell fingers=<N0> unitWidth="<W0> um"` -
   N0 and W0 of the measured device.
2. `model noun=import path=fits/fet.cmc source=<file> as=DcIv condition=["AmbientC=25","ReferencePlane=device"]`
   for each DC file, `as=SParams` for each multi-bias S file, and `as=LargeSignal
   condition=["LargeSignal.Measurement=PowerSweep"]` for each loadpull file, which is kept out of the fit and
   used only to validate. Run each with `dryRun=true` first.
3. `model noun=fit step=network` - `method=ColdFetThenMultiBias` when the S data has a forward-gate point at
   Vds = 0, `MultiBias` otherwise. Read the report: a value reported poorly determined or at a bound is locked
   in the `.cmc` (`Network.Variables.<name>.Lock`) only from independent evidence.
4. `model noun=fit step=current`, then `step=charge`, then `noun=check-charge`. When the DC data stops below
   the drain swing the circuit will reach, set `Steps.Current.Settings.Extrapolation` to `Tangent` first; when
   it stops below gate turn-on, fit `Ig` with the `Diode` equation.
5. Before validating a loadpull file, state where it was measured: `ReferencePlane` `probe` and the feed lines
   as `TwoPorts` pads when the kit says the plane is at the probe tips, and `LargeSignal.IdQuiescent` when the
   sweep was taken at a stated quiescent current.
6. `model noun=export output=models/fet.cmodel`, then `model noun=validate` against every data set. Each
   power sweep reports its small-signal gain and its output power and PAE at P3dB (P1dB if the sweep stops
   short of 3 dB), with the numbers in the tool's result. Set the tolerances in `Steps.Validate.Settings`
   `Tolerances` to the table below: `CompressionDb` 0.25 (output power at compression; `PowerDb` grades it when
   unset), `PowerDb` 0.5 (gain), `EfficiencyPoints` 3 and `SVswr` 1.2. S-parameters are compared at the biases in `SBiases`
   (the terminal voltages Vgs and Vds of the S data, the loadpull's bias among them) over the band in `SBand`.
7. A family measured at several sizes: see [Transistor families](#families).
8. Record the result in the device: its `Model`, the files it was fitted to and validated against, and in
   its `Description` what misses and by how much.

| Tools | Done when |
|---|---|
| `reference cmc`, `reference model-data`; the `model` tool's nouns above; `check path=<kit>/<process>.ctech` | `validate` meets the tolerances below on the held-out data, or misses by no more than the kit's own model does; `check` reports each device's model loading with its declared terminals |

| Quantity, at the loadpull's bias and frequency | Tolerance |
|---|---|
| S11 and S22, across the measured bias grid | complex VSWR between model and measurement ≤ 1.2, with \|ΔS\| beside it |
| Gain | ±0.5 dB |
| Output power at compression | ±0.25 dB - P3dB when the sweep reaches 3 dB of compression, else P1dB, both down from the sweep's peak gain |
| PAE at that point | ±3 points |

[Traps for this step](#traps-7).

<h3 id="step-8">8. Publish the devices</h3>

| Tools | Done when |
|---|---|
| `create what=libraryPart cell=<kit>/models/<device>.cmodel library=<kit> category=Devices part=<device>` (Model Composer's Export to Library) - the `.cmodel` the export wrote; a `.cmc` publishes only a model exported beside it | The part is listed under `Devices/` in the kit folder |

Publish again after a refit; every design on the kit picks it up. A device parameter spelled differently on
the part (the finger count is `N` and the unit width `W` on a published FET) names it in `Instance`, and
`check` on a schematic reports a placed device outside its validated range. A transistor whose `Devices`
entry has `Layout` `FET` and an `Artwork` is drawn by the FET generator when Update Layout places it (see
[its layout](#fet-layout)). A second model of a device (another fit, or a compiled one, under another part
name) draws that device's artwork when its `part.cpart` names it in `Device`. A device is drawn only on a layout
whose technology is its kit's: on another one, Update Layout skips it and says which technology to choose with
Change Technology…. [Traps for this step](#traps-8).

<h3 id="step-9">9. Prove the kit</h3>

Design on it as a user would. `create what=workspace path=<dir> name=<name> processKit=<kit>` (File ▸ New
Workspace…, Technology ▸ Process kit…). The workspace REFERENCES the kit, it never copies it: its technology
is the kit's `.ctech` and the kit's devices are a part library under the kit's name. A fix to the kit reaches
every design at its next open. If the kit moves, add it again under the same name (`import what=library
path=<kit> into=<workspace> name=<kit name>`): the parts and the technology both follow.

A workspace that already exists takes the kit through File ▸ Manage Libraries… ▸ Add…, File ▸ Import ▸ PDK… or
File ▸ Add Vendor Library… (`import what=pdk path=<kit> into=<workspace>`). Its devices are added at once. Its
technology becomes the workspace's when the workspace has none; when it has a different one you are asked, and
headless `technology` or `keepTechnology` answers. [Kits and Libraries](kits-and-libraries.html#technology) has
the table.

To offer a kit for every new workspace, add it under Settings ▸ Technology ▸ Add Process Kit…. It is listed
by its name, as "Process kit: <name>" in New Workspace's Technology list, and `new workspace --tech <name>`
takes it. It can be the default. Settings keeps only a link to the folder, a `<name>.ckit` file in its
technologies folder, so removing the kit there deletes the link and nothing else. A kit whose folder has
moved or been deleted is not offered. Settings still lists it, with a red icon: right-click it to open the
nearest folder that is still there, or remove it.

In the Library palette, the kit's devices are tiles, each drawing its symbol. That is the glyph its
`part.cpart` names (`FET`, `R`, `C`, `L` or `D` for a diode, anode first), or else its own `symbol/`.

A kit can also offer the foundry's compiled model of a device as a [native part](#native).

Then, with your own writing of a schematic and a test bench (`reference schematic`, `reference analyses`):

| Run | Tools | Done when |
|---|---|---|
| A MIMCAP and a SPIRAL, S-parameters | `run analysis=sparam` | Converges; the capacitor's reactance agrees with the kit's capacitance density × area |
| A placed FET, DC | `run analysis=dc` | Converges; the drain current at a measured bias agrees with the DC data |
| The same FET, S-parameters | `run analysis=sparam` | Agrees with the multi-bias S data at that bias |
| The same FET, a loadpull | `run analysis=lp` | Runs; its best load is near the measured one |
| The layout, DRC | Update Layout, then `check path=<layout>` | The FET and the passives draw without a violation; the unchecked rules are named |
| The layout, LVS | `lvs path=<cell>` | Layout and schematic agree |
| An EM setup on the stackup | `run analysis=em dryRun=true` | Reports the kit's stackup and no refusal |

<h2 id="native">Native parts: the foundry's compiled model</h2>

A fitted model is built from measurements. Some foundries also ship a compiled nonlinear model of each device. A
kit can offer that model as a **native** part beside the fitted one. Neither part replaces the other. They use the
same pins and periphery parameters, so a designer can swap one for the other on a placed device, and grading both
against the same measurements shows where each one is better.

```
<kit>/
  Devices/<device>/          the fitted part (step 8)
  Native/<device>_Native/    the native part
    part.cpart               names the device in Device, so it draws that device's artwork
    <device>_Native.ccell    the periphery parameters, N and W
    <device>_Native.cnl      the compiled core as an ExtDevice inside the linear network around it
    device-provider.json     the worker that evaluates the core, usually centry_worker
    models/                  the compiled library and its map file
```

The second category folder, `Native/`, shows as its own submenu under the kit in the Library palette.

| To | Where it is described |
|---|---|
| Write the folder, the `ExtDevice` line and `device-provider.json` | [Models a worker evaluates](model-library-format.html#worker) |
| Write the map file: the entry point, the parameter defaults, the temperature arguments | [The map file](model-library-format.html#worker-map) |
| Understand how a compiled model runs, and allow it | [How a kit's models are evaluated](pdk-integration.html#models). It runs only while **Settings ▸ Security & Permissions ▸ External Device Workers** allows it. |
| Grade it against measurements, with the statistics a fitted model gets | `model validate <device>.cmc --model <native part folder>` ([`model`](cli.html#model); the MCP server's `model` tool, `noun=validate`) |
| Write its validation report | `model report <device>.cmc --model <native part folder>`: DC, S-parameters and large signal against measurement |
| Give it the model's noise, and check it | [Noise](model-library-format.html#worker): turn the library's noise switch on in the map, make stand-ins for the foundry tool's ideal elements noiseless, and check the temperature a source sees |
| Compare it with the fitted model on the same benches | `model compare <device>.cmc --model <fitted .cmodel> --versus <native part folder>` |
| Draw it on a layout | Name the device in `part.cpart`'s `Device`, as for [a second model](#step-8) |

Run only a library you are licensed to run. circuitRF runs it unmodified and does not decrypt it. If the
measurements include a resistor the part does not have, such as a gate-bias resistor in the test structure,
grade a copy of the part folder whose `.cnl` adds it.

<h3 id="native-network">Where the network around the core comes from</h3>

A compiled library usually holds only the nonlinear core: the currents and charges between its own nodes. The
pads, feed lines and parasitic elements that join it to the device's gate, drain and source sit outside it, in
whatever places the device in the foundry's own tool, and so, often, does the scaling with `N` and `W`. The
native part's `.cnl` has to rebuild that network. Take it from the first of these that states it:

1. **The kit's readable netlists.** The subcircuit or element definition that places the device names the
   compiled model and wires its nodes; the formulas behind the device's symbol give each element's value from
   the finger count and unit width. Copy the topology, and write each value as an expression in `N` and `W`.
2. **The model handbook.** An equivalent-circuit figure, its element table, and any formula it gives for the
   extrinsic elements.
3. **The device's fitted network.** When nothing states it, place the core inside the extrinsic network of the
   device's [fitted model](#step-7) and say so in the part's `Description`: grading it then grades that pair,
   not the foundry's model.

The same source says which core node is the intrinsic gate, drain and source, and which are internal nodes. When
the part first runs, circuitRF probes the core and learns which nodes are free unknowns. That probe does not say
which pin is which. `CRF_WORKER_LOG` and the worker's refusals name the core's parameters and arguments.

Recover the network only from what the kit lets you read. Read compiled wiring code only with the licensee's
explicit agreement, never decrypt anything, and never answer a licence check the library makes. When a library
asks for a licence feature, stop and ask the licensee.

<h3 id="native-check">Checking a native part</h3>

Before grading a native part, check that it runs the device you meant. Then check it over a grid of sizes
([Making a kit accurate at every size](#accuracy)):

| Check | How | What a failure looks like |
|---|---|---|
| The core scales | DC at two finger counts and two unit widths | The current does not follow `N·W`: the core reads its size from other arguments, or is per unit and its wrapper scales it. The kit's netlist says which |
| The temperature unit | DC at the measurement's temperature, against the measured current | Far off at room temperature, or no convergence: the argument reads the other unit. Move it between `temperature` and `celsius` in the map |
| The process inputs | The first run | NaN, or a division by zero: a process-corner argument fell back to 0. Put its nominal value from the kit's process or corner definitions in the map's `defaults` |
| The range | Every finger count and unit width the `.ccell` allows | A network element defined only at some sizes. Give the `.ccell` parameters the same `Min`, `Max` and `Step` |
| The model | `model validate`, then `model compare` against the fitted part | Neither part is assumed better. Say in each part's `Description` where it is better |

A device whose element uses a model built into the foundry's simulator, such as a diode whose junction
capacitance comes from a built-in transistor model, cannot be native: the library does not contain that model.
Keep the fitted part.

<h2 id="netlist-models">Native parts: models delivered as readable text</h2>

A delivery may hold the models themselves: subcircuit netlists, tables of parameters per bias or size, S-parameter
files. Write them as a part whose `.cnl` is a `define`. No `.cmodel` is needed, and `fits/` stays empty. The folder is
the one a [kit passive](#kit-passives) uses, with `Kind` `Active`:

```
Devices/<device>/
  part.cpart       Pins, Parameters (the names and defaults on the define's parameters line)
  <device>.cnl     the define block
  symbol/          optional, when part.cpart names no glyph
```

Give the device its `Devices` entry in the `.ctech` under the same name, with its `Layout`. `check`'s summary then
counts it as a device with a model.

```cnl
define FET1 (g d s)
  parameters W=200 um  Temp=25
  r = W/200e-6
  dT = Temp - 25
  L:Lg g g1 L=20e-12
  R:Rg g1 gi R=2*r Temp=Temp
  R:Rd d di R=2/r Temp=Temp
  R:Rs si s R=1/r Temp=Temp
  SDD:X1 gi si di si I[1,0]=0 I[1,1]=0.2e-12*r*_v1 I[2,0]=0.05*r*(1-0.001*dT)*(1+tanh(2*(_v1+1)))*tanh(2*_v2)
  Inoise:Nd di si I=40e-12*sqrt(r)
end FET1
```

**Writing it**

- **Write values in bare SI** (`20e-12`, not `20 pH`) wherever an expression is involved.
- **A part file holds `define` blocks only.** A function defined with a name of its own is top-level, so write the
  equation out in the block, or generate the block with a script and keep the script.
- **State the substrate on every line element**: `H`, `T`, `Er`, `TanD`, `Sigma`. A part carries no technology, and a
  line without them runs on a default board. circuitRF warns when it does.
- **Quote a layer name** inside a `define`: `SignalLayer="MET1"`.
- **A table with one row per bias or size** becomes a parameter and nested `if()`. Use only the rows delivered; say in
  the parameter's description that values between them are not interpolated.
- **An SnP `File` is a literal name.** For a set of files, make one part per file, or place them all in one part and
  join the chosen one with `R=if(n==3,1e-6,1e9) Noise=no`.
- **Let the delivery's own tool write the calls**, if you are licensed to run it: place one of every part in a single
  schematic and save its netlist. It holds what the model files do not: the substrate heights and metal thicknesses, the
  growth added to each drawn width, and the arguments each part passes down. Take these over values in an EM stack file,
  which can be adjusted ones.
- **Leave the arm lengths out of a junction** (`MTEE`, `MCROSS`) when the part models the junction alone and lines carry
  the lengths. Its reference planes are then the edges of the crossing lines.
- **Keep every size law the delivery's netlist applies**, with its fixed terms. A capacitance often scales only in part
  with the gate width, the rest being per finger.
- **Look for a second netlist.** A delivery can choose another one by finger count, by connection or by variant, with an
  element the first does not have. Read what makes the choice, and compare one size of each.
- **Settle whether a table's rows count from 0 or 1**, by the operating point each row states.

**Delivered tables have mistakes.** Check every row before building on it:

- Work out each row's current per millimetre from the model and compare it with the bias the row names. A row that
  belongs to another size or bias shows at once.
- Lay the rows and sizes beside each other. Look for a value out of line with its neighbours, text in a number's place, a
  heading over the wrong column, and the same noise values repeated for every device.
- Repair only what the neighbouring rows make certain, and list it in the kit's `README`. Leave the row or the part out
  otherwise, and say which.

**A feed or pad given as an S-parameter file** must also be right at DC. Where the file has no 0 Hz row, circuitRF answers DC
with its lowest row and says so. Compare the device's DC current through the file: a file made for high frequencies can
hold a small negative resistance there, which moves the forward current of a diode.

**An equation the delivery names but does not print**

A netlist may call a device built into the simulator it was written for. Write the published law as an
[SDD](sdd.html) and check it against that simulator, if you are licensed to run it:

1. One transistor with plain parameters, most terms zero. Compare DC, then S-parameters, then a power sweep.
2. Turn on one term at a time. A difference then has one cause.
3. Check where each parasitic connects: inside or outside the access resistances. DC does not show it.
4. Check how the delay is applied: to the control voltage or to the current, and as a pure delay or a filter. The phase
   of S21 at the top of the band shows it.
5. Check the charges with a large drive, not only at small signal.
6. Check the temperature terms on both sides of the nominal temperature, for a fixed temperature and for self-heating.
   A law can act on the size of the difference, so the hot side agrees and the cold side is far off.
7. Read which parameters the law ignores in the form the netlist selects. A table can list values that do nothing.
8. Look for limits the netlist does not show. A built-in junction can become linear above a stated current, hold its
   forward-bias coefficient just below 1 and keep its potential above a floor. Compare current and capacitance of the bare
   junction against voltage, from reverse to full conduction, at three temperatures.
9. Change each parameter once and see the answer move. One that does nothing may be spelled differently here: a
   `Diode`'s zero-bias capacitance is `Cj0`.

Then compare the whole part, with its vias and at several widths and table rows, before drawing anything.

**What cannot be done.** A model delivered only encrypted has no native part. Say so in the kit's `README`, and build the
rest of the kit.

<h2 id="accuracy">Making a kit accurate at every size</h2>

A device can match its data at the size it was fitted at and be wrong at every other. Check a family over the whole
range its parameters allow, and settle each question below before publishing.

<h3 id="accuracy-grid">Check a grid of sizes, not one</h3>

- **Cover the corners.** Run at least the smallest, a middle and the largest finger count, each at the smallest, a
  middle and the largest unit width. Check both sides of any step in a formula, such as a value that changes above some
  finger count.
- **Write the error as a table of size.** An error that is the same everywhere is in the core or at the base size. An
  error that grows with `N` or `W` is a scaling rule.
- **Run DC, S-parameters and a power sweep.** DC sees the current and the resistances, S-parameters see the network,
  and the harmonics of a power sweep see the charges and the gate diode. A network error leaves DC perfect.
- **Report two numbers for S.** Give the complex VSWR between the two reflections and |ΔS| beside it. Use |ΔS| alone
  where |Γ| is near 1, and always for S21 and S12.

<h3 id="accuracy-network">Find each element's size law</h3>

One size cannot choose a scaling rule: it fits equally well under all of them. Measure the laws instead:

1. **Extract the network at each size from cold data** (`Vds` = 0), where the core is simplest. The pinched-off points
   give the capacitances and the conducting ones the resistances and inductances.
2. **Plot each value against `N` and `W`, then choose the rule.** The shape to expect:

   | Element | With more fingers | With wider fingers |
   |---|---|---|
   | Gate and drain inductance | Falls | Rises slowly or stays level |
   | Source inductance | Falls or stays level | Nearly level |
   | Pad and bus capacitance | Rises | Nearly level |
   | Gate resistance | Falls | Rises |
   | Source and drain resistance | Falls | Falls |

   A negative value, an inductance near zero, or a source inductance that grows with periphery is a wrong rule or a
   poorly determined fit, whatever its cost.
3. **Keep the base values and change only the rules.** If that removes the growth of the error with size, the rules
   were the whole problem and the device needs no new fit.
4. **Prefer a named rule.** A free exponent for each value follows the noise of the sizes it was fitted to. Use a
   [law](model-composer.html#network-laws) when a value is plainly a fixed part plus a scaled one.
5. **Compare with measurements at every size before and after**, and keep the change only where it is better overall.

After a size law changes, score everything the network touches again, noise as well as S-parameters. A law that improves
S can leave the minimum noise figure better and the noise resistance worse, and refitting the noise alone may not recover it.

<h3 id="accuracy-structure">Check the network's structure</h3>

- **Order matters.** Finger lines, the bus that joins them and the pad line are in series in a definite order. Swapping
  two of them, or drawing a bus as an open stub when the current flows through it, changes the output reflection at
  the top of the band and leaves DC unchanged. When only S22 drifts with frequency, try the other orders.
- **A leftover that equals an element is a wiring error.** When the error behaves like one inductance or capacitance,
  compare its value with the elements already in the network. An exact match means that element is missing, doubled
  or on the wrong node.
- **Zero every outside element before extracting the core's own.** One forgotten capacitor reads as a frequency
  dependence that no size law explains.
- **Confirm the pin order by swapping.** Exchange drain and source and run again. A symmetric device hides the
  mistake at `Vds` = 0 and shows it only in its feed lines.
- **Lines inside a device are short, narrow and thick.** Give each its own width and metal thickness rather than a
  standard 50 Ω line's, and check its loss and effective permittivity where the metal is as thick as the line is wide.

<h3 id="accuracy-switch">Switches need a capacitance to the wafer ground</h3>

A switch measured with its gate as the common terminal is fitted with the gate as the reference, so the fit has no node
for the wafer ground. The capacitance from drain and source to that ground comes out as zero. It loads the signal path
of a series switch, so the model's insertion loss is wrong at high frequency while its channel resistance is right.

After the fit, add a capacitor from the drain pin and from the source pin to node `0` in the model's
[network](cmodel.html#network), each a fixed part plus a `perPeriphery` part. Fit the four values to the on and off
S-parameters of all the sizes together. Judge a switch with the gate resistor it was measured with: a gate held at a
low impedance is a different circuit.

<h3 id="accuracy-diode">Compare siblings before trusting one sample</h3>

- **Divide each size's current by its area** and lay the sizes over each other. One that stands apart below turn-on is
  usually a leaking sample, not a different device. The other temperatures of the same size show which it is.
- **Read the fitted values across the sizes.** An ideality, a breakdown voltage or a recombination current that only one
  size has is the sample's.
- **Repair from a healthy sibling.** Scale its currents and junction charge by area, keep the damaged size's own lead
  elements, and say so in the part's `Description`.
- **The leak is in the S-parameters too.** Below turn-on it adds a conductance, and a supply at its current limit holds
  the junction away from the stated voltage. Leave those biases out by name.

<h3 id="accuracy-artwork">Check what every device draws</h3>

- **Place every device and run Update Layout.** Use a schematic with one of each, native parts included, at several finger
  counts, widths and lengths. Repeat after any change to the generator script, above all one that rewrites it.
- **Read what `check` says about the generators.** `check <file.ctech>` asks the kit's script which generators it offers and
  reports a device whose `Layout` is not one of them (`tech.process.device-layout-missing`, an error): Update Layout would
  draw nothing for it. A kit's script runs only once the kit is allowed on the machine, so a note that the generators were
  *not checked* is not a pass. Allow the kit, or pass `--trust-kit <kit>`. The summary line counts the devices with a
  layout; the rest draw nothing. The check proves that a generator exists, not that it draws the right shapes.
- **Give a part of another name its `Device`.** A native part draws with the device its `part.cpart` names in `"Device"`, or the
  device of its own name. With neither it draws nothing, which only Update Layout reports.
- **Compare sizes as well as parts.** See the points below.
- **Carry the marker layers.** Add every layer the process's own cells draw on, not only the layers that are
  fabricated: the recognition layers over pads, diodes, switches, capacitors and inductors. A rule deck reads them to
  tell one device from another, so artwork without them can fail a check it should pass, or skip one it should have had.
  A generator can only draw on a layer the technology has. Have it name each shape it leaves out in its
  `diagnostics`, and treat that message as a missing layer.
- **Compare by layer, not by eye.** Export the device to GDSII, subtract it from a drawing known to be right, then
  subtract the other way. Each layer should leave nothing in either direction. Align the two on the gates, since pads and
  vias may differ on purpose.
- **Test sizes that are not symmetric.** A helper that mirrors or shifts a row gives the right answer on a two-finger
  device and a wrong one with more rows. Check that every via lies inside its pad and that sources and drains alternate.
- **Give one option to both halves.** An option such as how many fingers share a source via changes the model's
  inductance and the drawing. Declare it once on the part, under one name, and read it in the network and in the
  generator. A fitted model is valid only for the option its data had, so leave the option off that part or say so in
  its `Description`.

<h3 id="accuracy-placed">Match the placed part, not only its layout cell</h3>

A part placed from a schematic can draw more than the layout cell behind it. Code that runs when the part is placed
may work out some of the cell's values, exchange or limit others, and add shapes. A generator that calls the cell with the
part's parameters as typed then draws something else.

- **Generate the reference from a schematic.** Where the kit's own design tool is available, place the part there, set
  its parameters and let that tool generate the layout, as a designer would. A cell drawn by itself, or a stored
  layout, proves only the cell.
- **Read the parameters back after placing.** Compare them with the ones asked for. Each one that changed is a rule the
  generator needs: a derived width, a limit, a rounding, a width and length exchanged.
- **Give the generator every drawing setting the part has.** A contact width, an underpass width or a lead length may
  follow the size by default and still be open to the designer. Working it out inside the generator hides it, and a design
  that sets it can no longer be drawn. Offer the same setting, with 0 meaning *follow the size*, and
  compare drawings with it at 0, below, at and above the default.
- **A result that fits no rule is often a setting.** A part may keep a width worked out from the size first asked for, after
  the size itself was corrected. Read all of the placed part's parameters, the hidden ones too, before
  calling a size an exception.
- **Find where the drawing changes form.** A contact appears, a strip splits in two, a lead moves to another metal.
  Sweep each dimension in small steps, and keep a test size on both sides of every change.
- **Vary one parameter at a time, then two.** A gap that follows the width and one that follows the spacing look the
  same while width and spacing are equal.
- **Measure the drawing of a fixed-size part.** A generator is given its own defaults for every parameter the part does not
  carry, so a part with no size parameters can draw the default size and pass every other check. Give the part its
  size, or let the generator read it from the device, and compare the outline with the size in the name.
- **Refuse a size the part does not allow.** Name the allowed range in the message. Changing the size silently
  leaves the schematic, the model and the drawing describing different parts.
- **Leave out layers that only serve a solver.** Some cells copy via or air regions onto helper layers for
  electromagnetic simulation. They are not masks. Say in the kit's notes that they are not drawn.
- **Judge curved edges by width, not by area or count.** Two tools place the points of an arc differently, which leaves
  many thin slivers. Shrink what is left by half of a small width: what vanishes is rounding, and what stays is a
  real difference. Report the width at which a layer comes out empty.
- **Check the flats of a polygon drawn as a circle.** A width may be measured across the flats or across the corners, and
  the two differ by the cosine of half the angle between corners.

A round spiral inductor needs the most care, since each of its rings is such a polygon:

- **Compare in the ring's own coordinates.** Find the ring's centre in both drawings first. Lining up the outlines hides an
  error in the leads as a shift of the whole coil.
- **Read the widening factor from the drawing.** A part may use a rounded constant instead of the exact cosine. The difference
  is a few nanometres on one strip and adds up with every turn.
- **Apply the factor to every inset too.** A second metal or a via drawn inside the strip sits further in at the corners
  by the same factor. The leads and the outline around the coil may use the plain width.
- **Test every fraction of a turn the part allows.** Each fraction ends in its own lead arrangement.
- **Test the smallest opening and the widest strip together.** The bridge, the first via and the first quarter turn change
  form there. Refuse an opening the part does not allow.
- **Allow for rounding when looking for a corner.** A corner that lies exactly on a cut line can fall on either side of it
  once it is rounded to the grid. A strict comparison then loses a piece of the lead at some sizes only.
- **Expect short edges to be left out.** Where a cut lands just past a corner, a part may end the ring on the neighbouring
  side instead, so the short edge between them is never drawn. The shortest edge kept can differ between metal and via,
  and between the inner and outer edge of a ring. A lead that starts there can change width with it.
- **Tabulate a leftover corner before calling it rounding.** List the length of the short edge for every size, split by layer
  and by inner and outer edge, and mark where the drawings differ. A clean split between short and long is a rule.
- **Confirm a rule on sizes that were not used to find it.** A limit read from a set of drawings always fits that set.
- **Run the comparison on the installed kit's own output.** A separate test script may clip polygons differently and miss
  such a notch.

<h3 id="accuracy-power">Compare a power sweep as a designer reads it</h3>

- **Plot gain, drain efficiency, PAE, AM-PM and both parts of the input impedance against drive.** Output power alone can
  agree while the drain current or the input match does not.
- **Use small drive steps.** A coarse sweep steps over the knee, where models differ most.
- **Compare input impedances as a VSWR too.** An error of a few ohms is small on a high impedance and large on a low one.
- **Repeat the sweep cold and hot.** Run it at the lowest and highest temperatures the kit is meant for as well as at room temperature.
  A size law or a bias shift that is right at one temperature can be wrong at another.
- **Include self-heating.** Check that the device's own heat path is active by reading its temperature rise against the power
  it dissipates. To add a package, set each point's device temperature to the base temperature plus the added thermal
  resistance times the dissipated power, and repeat until it settles. Do this separately in each simulator.
- **Name the reference.** Say whether a part is compared with measurements or with another model, at which sizes, biases
  and frequencies. A part fitted to measurements also differs from a model that itself misses them.

<h3 id="accuracy-noise">Compare noise, cold and hot</h3>

A part can match in DC, S-parameters and power and still have the wrong noise. Run S-parameters with `Noise=yes` at two
or more sizes and at the lowest, nominal and highest temperatures. Compare `NFmin`, `Rn` and `Sopt` together:

- **NFmin alone hides errors.** `Rn` and the optimum source can be far off at a correct NFmin. Compare `Sopt` as a VSWR.
- **Silence every helper element.** A resistor that only carries an internal quantity (a delay, a control voltage, a
  thermal node) makes thermal noise like any other. Give each `Noise=no`: one left noisy can swamp everything else.
  If the delivered netlist leaves one of its own noisy, and it sits on a node that steers the device, it can
  be all the noise the model reports. Silence the helpers one at a time to find out. Carry it if the part must match,
  and write in the `Description` that this noise is not the transistor's.
- **Give each resistor the noise temperature the delivery states.** Some models fix it, so their noise does not follow the
  ambient. A resistor with no `Temp` follows it.
- **Resistances inside one built-in device can differ.** One may keep the nominal temperature for its noise while the others
  follow the ambient. It shows only away from nominal, and only on devices where that resistance is not near zero, so
  compare one that has it.
- **Compare the delivered models with each other.** A small-signal model with measured noise and a large-signal model
  with a default noise law can be decibels apart. Say in the kit's `README` which one to use for noise.
- **Look for a resistance inside a source element.** An output resistance written as a parameter of a controlled source is
  usually noiseless. As a separate resistor it needs `Noise=no`.
- **A model can state no noise at all.** Its NFmin is then a ratio of two near-zero numbers and means nothing: compare `NF`
  in 50 ohm, and write in the part's `Description` that it carries no noise. Use the small-signal part for noise.
- **An impedance block is noisy in circuitRF by default.** A `Z_Port` with a positive real part makes thermal noise.
  Delivered models often leave such a block (a via, a feed) noiseless: write `Noise=no` on it. An `Rn` error that scales
  with absolute temperature points here.
- **An equation-defined device is noiseless.** Add its noise with `Inoise` and `Vnoise`; the run names each noiseless part.
- **A constant error in `Rn`** over frequency points to a noise voltage in the source lead. One growing with frequency
  points to a gate current or a capacitor's branch.
- **Carry every noise source the delivered model has**, in the core and in the network around it. A noise voltage is a
  short and a noise current is an open to DC, S-parameters and a power sweep, so a missing one shows in no other check.
  List them from the netlist first, and do not merge the two nodes a noise voltage joins.
- **Follow the delivered model by default, even where measurements disagree.** A designer who moves a circuit with the
  same parameters expects the same noise. If measurements favour more or less noise, offer it as a parameter whose
  default is the delivered model's.
- **Let the difference name its cause.** Turn `NFmin`, `Rn` and `Sopt` into the 2 × 2 noise correlation matrix on each
  side and subtract. One non-zero eigenvalue is one missing source; two are two. A negative eigenvalue means the part has
  noise the model lacks, or the model subtracts some. Then add one trial source at a time: the right place leaves
  nothing over at every frequency with one value.
- **Check the units of a source.** A density may be stated in volts or amperes per √Hz, in their squares per Hz, or with
  a nano or pico implied. Settle it at one size, then confirm it at another.
- **Plot each source against size.** A formula can pass through zero or a pole inside the range its parameters accept,
  and a resistance that turns negative gives negative noise power. Find that size, keep the part's `Min` and `Max` inside
  the sizes the process offers, and compare there.

<h3 id="accuracy-trapping">Trapping and dispersion</h3>

A comparison of S-parameters in the operating band and of DC curves can agree everywhere and still miss how the model goes
from one to the other.

- **Compare gm and output conductance from 10 Hz to 1 GHz at every bias the model has.** Take the real parts of Y21 and Y22.
  Trapping and self-heating show as steps. A step at the wrong frequency is a wrong time constant, and a step that only one
  side has is a missing branch.
- **A low-frequency branch hides a wrong law when its capacitor is small.** The resistance in series with it then changes
  nothing that can be measured. Compare the device whose capacitor is largest, at a low drain current. Versions of one
  published law write this resistance differently, so measure it: make the capacitor very large, and the extra output
  conductance at 1 Hz is one over the resistance.
- **Look for leaks from your own helper circuits.** An averaging filter on a noise source or a bias sense has a corner
  frequency, and below it the helper adds to the signal current. Check that gm near 10 Hz equals the slope of the DC curve.
- **Give a bias-averaging helper the right speed.** An element that follows the bias and not the RF swing needs a small
  averaging circuit. Its time constant must be long against an RF period and short against the trap's own recovery. One as slow
  as the trap leaves S-parameters, power and noise correct and spoils the recovery. Only the step test shows this.
- **Compare the recovery after a step, once for the drain and once for the gate.** Rest at the bias and step the drain;
  then hold the drain and step the gate up from pinch-off. Follow the current over about ten time constants. A model can lag
  on one terminal and not on the other. A model with a frequency-domain delay is refused by the transient analysis: run a
  copy without the delay when the recovery is thousands of times slower, and say so.
- **Check whether a trap holds back the gate's forward current.** In some models the trap's state shifts the gate
  junction as well as the drain current. A large RF swing keeps the trap filled from its negative peaks, so the gate
  conducts only at a much higher peak voltage than the DC curve shows. A part that follows the DC curve then clamps the
  swing too early: DC and S-parameters agree, but gain, efficiency and gate current at saturation do not. To find it,
  drive the gate alone, from well below the trap's recovery frequency up to the band, and compare the average gate
  current with what the DC curve gives at the same peak. Then rest the gate at several reverse voltages, step it
  forward, and turn the current at the edge into a voltage shift against the DC curve. The shift against rest voltage
  and the recovery times give the model: trap states filled by the negative gate voltage, shifting the junction by
  D(state) − D(−v), so that DC is unchanged. Self-heating looks similar, but if the forward current falls with
  temperature and still rises after the step, the cause is not heat.
- **Use the same integration rule on both sides.** The trapezoidal rule can ring after a steep edge, and two simulators
  ring differently. A second-order Gear rule on both removes it.
- **Find which side is wrong before changing the model.** Tighten the tolerance and halve the step on one side, then on the
  other. If neither answer moves, the difference is in the model. If you run one side again, keep the same time window.
- **Carry the same sweep up to 100 GHz.** It costs little and shows a wrong delay or a missing lead. It proves that the two
  models agree there, not that either one describes the transistor.
- **Report it.** If the reference model has trapping, the kit's comparison report shows both tests.

<h3 id="accuracy-blackbox">A transistor you can run but not read</h3>

Some models are delivered encrypted. Under a licence that lets you run the model, its currents and S-parameters can
be recorded and stored as tables in a [composed model](cmodel.html). Say in the `README` that such a part reproduces the
foundry's model, with its error, and is not the foundry's model. Never decrypt or decompile a delivery.

1. **Hold the channel temperature.** If the part has a thermal pin, switch its own thermal network off and put a voltage
   source on the pin. The source's voltage is the temperature and its current is the dissipated power. Where that power is
   less than Id·Vd by Id²·R, the model has a resistance R that it does not heat, and that R belongs outside the current table.
   Repeat at two other ambient temperatures: R can follow the ambient and not the channel.
2. **Find the trap states one at a time.** A DC curve mixes the bias with the charge the bias has trapped. Rest the part at a
   quiet point, step to the target within nanoseconds, and read the current at the edge. Change only the resting gate voltage,
   then only the resting drain voltage. The states are separate when the effect of one is the same at every value of the
   other.
3. **Time both directions.** Filling is often far faster than emptying. Step the rest voltage both ways and
   check whether the time constant depends on the size of the step.
4. **Rest where no current flows.** A step that starts from a conducting point often does not converge. Resting at zero
   drain voltage, or below pinch-off, reaches the same trap states.
5. **Tabulate the current against the gate and drain voltages, each trap state and the temperature.** Put the nodes where the
   circuit works: an amplifier holds its traps near the most negative gate and the highest drain voltage of the swing. Leave
   one node out and interpolate it to see whether the spacing is fine enough.
   Do this for temperature too. The strength of a trap can fall exponentially with temperature, and four temperatures may
   then be too few.
6. **Test each width law on its own.** The current per millimetre, the gate resistance and the trap strength can follow
   different powers of the width. [`SizeExponents`](cmodel.html#fields) gives a trap state its own power.
   Measure the thermal resistance the same way: it often falls more slowly than one over the width.
7. **Check with data the tables did not use:** rest points between the nodes, other sizes, other temperatures, and a power
   sweep, where the traps settle by themselves.

For the S-parameters, find the network from the outside in:

- **Start below pinch-off.** With no channel current, the leads, the access resistances and the capacitances are all that is
  left. Fit several drain voltages together, with one set of leads and separate capacitances for each voltage.
- **Then fit the inner elements at each bias, with the leads fixed.** Leave out the frequencies where a trap still moves. A
  residual that is largest at the lowest frequency is the trap and not a missing element.
- **An access resistance can exist only at RF.** Compare the on-state output resistance at DC with its value at 100 MHz. If it
  steps up in between, an inductor lies across part of it. The frequency of the step gives the inductor, and that part must
  be left out when the DC current is tabulated against the inner voltage.
- **Ask which voltage a capacitance or a trap follows.** It can be the voltage at the terminals and not the one inside the
  access resistances. The two differ most at the knee, and a small error there at high current is the sign of it.
- **Test what the delay acts on.** A delay may apply to the whole drain current and not only to the gate's part of it. The
  two differ most at a high drain voltage.
- **Plot each capacitance before choosing a formula.** Many laws separate into a part that depends on the gate voltage and a
  part that depends on the drain voltage, and each is then one tanh.
- **Check whether the capacitances come from one charge.** They do if the change of Cgs + Cgd with the drain voltage equals
  minus the change of Cgd with the gate voltage. If not, the model multiplies a capacitance by the rate of change of a
  voltage, and a charge law cannot reproduce it under a large signal.

Useful details: a pulse source's value may add to the dc value of the same source, so state one of them. A fixed time step
is often faster than an adaptive one that stalls at the edge. Extrapolate back to the edge from a few microseconds of
record when the fast trap moves during the pulse.

<h3 id="accuracy-inductor">Inductors above their first resonance</h3>

An inductor model can have the right inductance and still be wrong over half the band. Compare S-parameters well past the
first resonance, and at the largest turn count the part allows, where the first resonance is lowest.

- **One inductance with a capacitor at each end resonates once.** A coil of several turns resonates again and again. Use a
  part that calculates each side, such as `SPIRAL`, `OSPIRAL` or `RSPIRAL` ([Components](components.html#spiral)).
- **Check the inductance at the lowest frequency first, for every size.** If it is off by a different amount at each size,
  the sizes are being translated wrongly: sides counted as turns, an inner opening taken for an outer one, or half a turn
  left out. Nothing at higher frequency can be fitted until that is right.
- **Then compare the capacitance at each end against frequency.** Work it out from Y11 + Y12 and from Y22 + Y12. A coil's own
  capacitance changes as the resonance is approached. A part that stays flat does not belong to the coil: give
  it a capacitor of its own at that end.
- **See whether the underpass width moves the resonance.** If it does, the capacitance where the way out crosses the turns
  matters, and its gap and permittivity must be right.
- **Fit one set of corrections over all sizes together.** A set that fits one coil perfectly can be wrong for the next. Start
  with low frequencies and widen the band in steps, or the fit settles on the wrong resonance.
- **Check that the reference is passive.** At each port the power reflected plus the power transmitted must not be more than
  the power sent in. A closed-form inductor model can break this near a high resonance. Leave those points out of the
  comparison and say so in the report.

<h3 id="accuracy-tools">When a check itself misleads</h3>

- **State the temperature on both sides.** Simulators start from different room temperatures, and two degrees is enough to
  look like a capacitance error in a junction. Write `temp=25` in the bench.
- **An efficiency above 100 % can be the delivered model's.** A model written as capacitances instead of charges need not
  conserve energy under large drive. Confirm it in the reference simulator, then say so in the `README`.
- **Bias the bench as the model expects.** A missing gate resistor, a swapped pair of ports or a sweep returned in
  another order looks like a model error. Check one point by hand first.
- **A power sweep that stops early may be the solver.** Near hard overdrive a missing point says nothing about the
  model. Compare the points both sides solved, and report the rest as not solved. Compare the error
  left with the currents in the circuit before loosening the tolerance: an error of milliamperes is not a solution.
- **A simulator can write values for a point that did not converge.** Read its log, leave those points out, and say how
  many. A sweep with a smooth curve through such a point proves nothing.
- **An ideal element far out of scale can be the whole error.** A huge "open" resistance, a tiny short or a choke of
  many henries can leave rounding that reads as noise or current, on either side. Change its value by a thousand: a
  real result does not move.
- **An unexplained number is not a result.** A negative noise figure, a gain that jumps at one point or a part that differs
  from itself at its default size is a defect in the model, the bench or the simulator. Find which before comparing more.
- **Correct the source as well as the part.** When parts are generated by a script, or a step follows the fit, change
  the script or record the step beside the fit. The next export otherwise brings the error back.
- **Every copy of a model must change together**: the one in `models/` and the one in the published part's folder. Then
  run `check` on the kit.

<h2 id="rules">Design rules from a manual</h2>

A manual states its rules as numbered rows: a description, a value, and a column saying *min*, *max* or
*fixed*. Keep the manual's rule number as the rule's `Name`, so a DRC report and the manual use one name.
Every row becomes one of three things.

**A rule kind, on a layer.** The column decides the kind:

| The row says | Kind |
|---|---|
| width *min* / *max* | `MinWidth` / `MaxWidth` (`ParallelEdgesOnly` for "parallel check only": sharp corners are then not reported) |
| length *min* / *max* | `MinLength` / `MaxLength` |
| spacing *min*, one layer | `MinSpacing` (`NetScope` for "different net only") |
| spacing *min*, two layers | `MinSeparation` |
| X enclosed by Y *min* / *max*, Y extends beyond X | `MinEnclosure` / `MaxEnclosure`, region A = Y, region B = X |
| overlap *min* | `MinOverlap` |
| area *min* | `MinArea` |

A *fixed* value is two rules under the one name: the minimum and the maximum at the same value. A
"dimension 20 x 40 fixed" is four: `MinWidth` and `MaxWidth` at 20, `MinLength` and `MaxLength` at 40.

```json
{ "Name": "BV.1", "Kind": "MinWidth",  "Layer": { "Layer": 8, "Datatype": 0 }, "ValueDbu": 20000 },
{ "Name": "BV.1", "Kind": "MaxWidth",  "Layer": { "Layer": 8, "Datatype": 0 }, "ValueDbu": 20000 },
{ "Name": "BV.1", "Kind": "MinLength", "Layer": { "Layer": 8, "Datatype": 0 }, "ValueDbu": 40000 },
{ "Name": "BV.1", "Kind": "MaxLength", "Layer": { "Layer": 8, "Datatype": 0 }, "ValueDbu": 40000 }
```

**A rule on a derived region.** Most rules written in words are `MustBeEmpty` on a region built with the
layer-expression grammar (`reference technology`):

| The row says | Region that must be empty |
|---|---|
| no overlap between X and Y | `and(X, Y)` |
| X must overlap Y | `not_interacting(X, Y)` |
| X forbidden on Y without Z | `not(and(X, Y), Z)` |
| X only inside Y, X fully enveloped by Y | `not(X, Y)` |
| each Y touches at most one X | `interacting(Y, X, 2, )` |
| no holes in X | `holes(X)` |

A rule about part of a layer measures a region too. A transistor's gate length is the width of
`and(gate, active)`; a resistor's length between its contacts is the length of `not(resistor, metal)`;
"spacing 8 where the metal is wider than 40" is a `MinSeparation` from the wide metal,
`interacting(M, sized(sized(M, -20000), 20000))`, to `M`: shrinking by half of 40 and growing back keeps
exactly the parts wider than 40.

**An unchecked rule**, with its reason:

| Reason | Typical rows |
|---|---|
| `NoRuleKind` | a fixed spacing; a corner radius or chamfer; an aspect ratio; an area ratio; an enclosure stated in one direction only; a grid or an angle |
| `Conditional` | a rule that applies only with a process option, or only to a device that has no layer of its own ("except a capacitor on a via") |
| `Prose` | "each gate finger is fed from one side", "the gate layer draws gates and nothing else" - usually drawn right by a device's layout generator; say which in `Note` |
| `NotGeometric` | how the artwork is submitted, naming, references to another document |

A DRC run on the technology ends its report with every unchecked rule by name and reason, in the Messages
panel and in `check`. A clean run then means the layout meets the rules that were checked, and says which
were not.

**Devices for LVS.** A transistor or a Schottky diode is a `DeviceRules` entry with a `Fingers` region.
The terminals are the gate, then the ohmic contacts, and the formulas may use `Fingers`, `FingerWidth`
(each finger's length across the active region, in metres) and `FingerLength`:

```json
{ "Name": "FET", "Kind": "Transistor", "Body": "interacting(30/0, 32/0)",
  "Terminals": ["32/0", "31/0"], "Fingers": "and(32/0, 30/0)",
  "Parameters": { "NOF": "Fingers", "UGW": "FingerWidth * 1e6" } }
```

The contacts alternate source and drain along the channel. With an even finger count the outer ones are
the source; with an odd count the artwork does not say, and the run reports which it took. For the gate
and the contacts to reach the metal drawn over them, list the ohmic and gate layers as drawing layers of
the first metal's stackup conductor: two drawing layers of one conductor are one net where they overlap.

<h2 id="families">Transistor families and their layout</h2>

A handbook declares each transistor family scalable in finger count `N` and unit gate width `W`, and measures
it at a few sizes. A family is one model, fitted at one size and scaled to the rest:

1. **Fit every measured size** as its own `.cmc` in `fits/`, each with its own `fingers` and `unitWidth`, as in
   step 7 of [the method](#method). The network step at least; the base size (the one with the most data,
   usually the one with loadpull) all the way to export.
2. **Choose the scaling rules from the sizes:** `model noun=scale path=fits/fet-4x50.cmc
   sizes=["fits/fet-2x50.cmc","fits/fet-4x100.cmc"]` (`model scale … --sizes a,b` on the command line). Each
   network value gets the rule that carries the base value to every other size with the smallest error:

   | Rule | Factor | Typically |
   |---|---|---|
   | `fixed` | 1 | pads and leads that are the same at every size |
   | `perFinger` | `N/N0` | pad capacitances that grow with the fingers |
   | `perFingerInverse` | `N0/N` | lead inductances, when wires and vias are added with the fingers; a per-finger resistance |
   | `perPeriphery` | `N·W/(N0·W0)` | inner capacitances |
   | `perPeripheryInverse` | `N0·W0/(N·W)` | source and drain resistances |
   | `perWidthPerFingerInverse` | `W·N0/(W0·N)` | gate resistance |
   | `perWidth` | `W/W0` | a feed that runs the finger's length |
   | `perEffectivePeriphery` | `N·(W + ΔW)/(N0·(W0 + ΔW))` | as the core, with its width offset |
   | `perEffectivePeripheryInverse` | `N0·(W0 + ΔW)/(N·(W + ΔW))` | source and drain resistances with a width offset |

   A value that is a fixed part plus a scaled one (a lead of a fixed length feeding fingers in parallel) follows none of
   these. Draw it as a [law](model-composer.html#network-laws) in the network's cell, `Ld = Lfix + Lf*N0/N`, and fit the sizes
   in one document: `model scale` leaves a law and the values it reads alone.

   Run it with `dryRun=true` first and read each line: the rule, its RMS error across the sizes, the next
   best, and any rules the sizes cannot tell apart. Then export the base size again. Check the result at every
   size: [Find each element's size law](#accuracy-network).
3. **Validate the family at every other size:** `model noun=validate path=fits/fet-2x50.cmc
   model=models/fet.cmodel` places the family model at that document's size and compares it with that size's
   DC, S-parameters and loadpull. The core's currents and charges scale with `N·W` by construction; this is
   where that is checked.
4. **Record what misses.** A size outside the tolerances stays in `ValidatedSizes` only if the kit's own model
   misses as much; otherwise say in the device's `Description` which sizes miss and by how much.

<h3 id="fet-layout">The transistor's layout</h3>

The `FET` layout generator draws a multi-finger transistor from the technology alone. Use it when the kit has
no transistor cell of its own; when it has one, draw the device with [the kit's cells](#kit-cells). Name it in
the device's `Layout` and give the device an `Artwork`:

```json
{ "Name": "FET-A", "Kind": "Fet", "Layout": "FET",
  "Artwork": { "Gate": "Gate", "Ohmic": "Ohmic", "Active": "Mesa", "ContactGap": 8 } }
```

| Artwork field | Meaning | Absent |
|---|---|---|
| `Gate`, `Ohmic`, `Active` | the drawing layers, by their names in the layer table | required |
| `Marker` | a recognition layer drawn over the device | none drawn |
| `GateLength` (µm) | the gate finger's width | the gate layer's minimum width |
| `ContactWidth` (µm) | an ohmic contact's width across the fingers | the ohmic layer's minimum width, else three smallest features |
| `ContactGap` (µm) | source-to-drain space, the gate centred in it | gate length plus twice the gate-to-ohmic separation rule |
| `Source` | `Via` or `Airbridge`, when an instance does not say | `Via` if the process has a substrate via |
| `Topology` | `Bus` or `Pads` (below) | `Bus` |
| `GateTab` (`Pads`) | the layer each finger's tab and anchor are drawn on, by name | the gate layer |
| `GateCover` (`Pads`) | a layer drawn over every gate, such as the lift an air bridge needs under it | none drawn |

The generator's parameters are `N`, `W`, `Source` and `Device` (the device whose artwork it draws; a placed kit
device passes its own name). It draws `N` fingers of length `W` across one active island, fed from a gate bus
on one side only; `N + 1` ohmic contacts alternating source and drain, each with base metal inside it; the
drains joined on the bridge metal to a drain manifold; and the sources joined by an air bridge to a pad
above and below the island, each with a substrate via in the `Via` variant. Enclosures, the via's size and its
pad come from the design rules, so the device it draws meets them; the rules a manual states in words (one-sided
feed, the contact spacing, the finger shape) are what it draws by construction - record those as `Prose`
unchecked rules naming the generator. The pins sit on base metal at the pad edges, the plane the model was
fitted at: 1 the gate, 2 the drain, 3 the source.

`Topology: "Pads"` draws the layout a process whose outer sources ARE the via pads asks for. The two outer
sources are pads (in the `Via` variant each holds a substrate via inside its ohmic, base-metal, via and
bridge-metal enclosures); the inner sources are strips with a via to the bridge metal. Each finger leaves the
island on the left into a tab of its own under the base metal, the tabs joined by a base-metal gate bus, and
ends on the right in a small anchor. The drains leave on the right on base metal to a manifold. The `GateCover`
layer is drawn over each source-gate-drain-gate-source cell, and in the `Airbridge` variant the sources are
joined by bridge-metal air bridges over it, as many as the bridge's maximum width needs. `W` is the finger's
length over the island. A unit width shorter than a via pad is drawn with the pads overhanging the channel,
and the generator says so. Update Layout places no ground via beside a source the part already grounds
through its own via.

`lvs` reads a placed device as the generator's part, and `lvs --recognize` reads the drawn fingers back with
the transistor `DeviceRules` entry, so the two agree on `NOF` and `UGW`.

<h3 id="kit-cells">A device drawn by the kit's own cells</h3>

When the process's own cells may be used, draw the devices with them rather than with the `FET` generator:
the device is then the one the foundry draws and its checks expect.

**The kit's own drawing routines come first.** When the kit carries a routine that draws a cell (its
parameterised-cell code, or a stored layout per size) and its licence lets you use it, the generator runs that
routine or reads that layout. It does not draw a new cell of its own. In this order:

1. **Run the kit's routine as it is.** Evaluate its readable code from the generator script, or read its
   stored cell, so the geometry at every size is the foundry's. Code written in another language than Python
   is ported: translate it routine by routine, keeping its structure, its arithmetic and its snapping to the
   grid, or have the generator interpret the part of that language the code uses. Either way the result is the
   foundry's routine, not a new drawing. Compare it with the kit's stored layouts at the smallest, a middle and
   the largest size.
2. **Rebuild only the part that cannot run.** Where a helper is encrypted or calls into its own tool's
   library, rebuild that helper alone, from the readable code that calls it, and check the result against the
   kit's stored layouts. Never decrypt it.
3. **When no drawing code can be read, ask for a few drawings.** Compiled drawing code and binary cell libraries leave only
   the manual's figures and the design rules. A cell drawn from those can pass the rules and still differ from the
   process's on every layer: say in the kit's `README` that the artwork is approximate and not for tape-out. Ask the
   licensee for one GDSII export of each cell at several sizes and [draw from those](#kit-cells-drawn).
4. **Write a new routine only for a cell the kit does not draw.** Fall back to the `FET` generator only when
   the kit has no transistor cell at all.

A kit's cells are drawn by a Python generator script that the kit carries
([PDK Authoring](pdk-authoring.html#python) gives the contract):

1. **Put the script in the kit folder** and declare it with a `pcell-generators.json` at the kit's top level
   ([declaring](pdk-authoring.html#declaring)). A workspace finds the generators of every kit its `.cws`
   references, as a part library or as the default technology's folder, wherever the kit lives. The kit
   runs only once it is allowed to: the application asks when the workspace opens; `check --trust-kit <kit>`
   allows it for one headless run.
2. **Name the generator in the device's `Layout`.** It is handed the placed part's own parameters - `N`
   and `W`, `W` in database units when declared as a length - and `Device`, the device's name, so one
   generator can serve a family and a fixed-size part can read its size from its name. A device published
   once per size (a diode per measured cell) needs one `Devices` entry per part, each naming the generator:
   a placed part finds its entry by name.
3. **Return the pins in the order of the part's terminals** - `1`, `2`, `3` for the `define` line's
   `g d s` - each on the edge of the cell's own pad and facing outward. A source pad holding a substrate
   via grounds itself, and Update Layout places no ground via beside it. A cell often marks one terminal
   with several shapes: the pad, and the finger arms that reach the same edge. The pin spans all of them
   along that edge, merged, never the first one found ([trap](#traps-8)).
4. **Check every validated size.** `check` on a layout holding the cell runs the design rules, and `lvs`
   on a cell placed by Update Layout compares it with its schematic. A rule the foundry's own cell breaks
   was transcribed too broadly: narrow the rule, not the cell.

<h4 id="kit-cells-drawn">Cells from exported drawings</h4>

A handful of exported drawings gives a cell that is exact at every size, with no drawing code:

1. **Ask for the right sizes.** For a cell with *n* size parameters, *n* + 3 drawings where the parameters change
   independently, none of them multiples of each other. Ask for the pin positions too, and for the parameter values the
   tool kept: it may have snapped or ignored the one typed.
2. **Match the outlines.** When every drawing has the same polygons in the same order with the same corner counts, each
   corner's coordinate is usually a constant plus a factor times each parameter. Fit those by least squares. The largest
   error over all drawings should be 0 nm: there are more drawings than unknowns, so an error means a missed rule.
3. **Where the outline changes** with a count (turns, fingers), fit each count on its own.
4. **Where it changes with a continuous size**, as a transistor's can when a strap or via no longer fits, ask for every
   size the step allows and keep only those that a straight line between neighbours does not give.
5. **Store the numbers in a data file** beside the generator script and name it in `dataFiles`. Refuse a size outside the
   drawn range.
6. **Compare through circuitRF**: place each size, export GDSII and take the exclusive-or against the drawing on every
   mask layer, at sizes the fit did not use as well.

**What a ported routine maps onto.** The generator API covers the drawing operations a foundry routine
uses, so a port keeps them rather than approximating:

- **Circles, donuts and arcs** become polygons at the side count the routine asks for, placed as the kit's
  own tools place them (a vertex on the circle, or the circle inscribed), because the facets set the spacing
  the rules measure. A round spiral drawn with fewer sides than the kit's is a different inductor.
- **Layer booleans** (and, or, not, xor) and **sizing** go to `clip` and `offset`
  ([PDK Authoring](pdk-authoring.html#python)), which circuitRF computes as its own editor does. A cut ring
  may touch or cross itself.
- **A shape with a hole** is one `Polygon` with `holes`, not two shapes.
- **Same-layer metal that overlaps**, such as a turn and the arm leaving it, may be merged with `clip("or", ...)`
  for a tidy drawing; it is one conductor either way.
- **The routine's parameter limits** (minimum, maximum, step) are declared on each `Parameter` with `minimum`
  and `maximum`, which the editor shows. They are advisory, so the generator refuses a value outside the kit's
  range itself, with a diagnostic that names the range. Take the range from the foundry's own definition of the
  cell: the layout cell's parameter checks, or, where those state none, the range checks the kit's simulator-side
  definition of the same component makes. A range read off what passes DRC is not the foundry's: a size the
  routine was never meant to draw can pass the rules and still not be a device the foundry characterised.

**A built-in passive drawn by the kit's cell.** A MIM capacitor, thin-film resistor or ground via is
circuitRF's own part, not a kit device, so it has no `Devices` entry to name a generator. Name it in
`PartLayouts` instead: `"PartLayouts": { "MIMCAP": "KIT_MIM", "TFR": "KIT_TFR", "VIAGND": "KIT_VIA" }`.
The generator is handed the part's own parameters (`W`, `L`, `N`, `FromLayer`, ...) and returns the
part's pins: `1` and `2` in the part's order, `A` for a ground via, which grounds itself. A part the
generator does not cover is drawn by circuitRF's own, and Update Layout says so when the generator is not
registered in the workspace. LVS reads the cell as the part it replaces, so it compares as a MIM, a
resistor or a ground via.

<h3 id="kit-passives">The process's own passives</h3>

A process offers passives circuitRF has no part for - a spiral with the process's underpass, a mesa
resistor, a probe pad, a capacitor over a back-side via - and others whose cell takes parameters circuitRF's
part does not. Each is a kit part of its own, taking the cell's own parameters and drawn by the kit's cell:

1. **A generator for the cell**, in the kit's generator script, declaring the cell's own parameter names
   (`W`, `S`, `N`, `L2`, ...) and returning one pin per terminal on the terminal's top metal, on the edge
   nearest the cell's outline. A pad's pin is at its centre.
2. **A model part in the kit's library** ([model library format](model-library-format.html)): `part.cpart` with
   `Kind` `Passive`, a `.ccell` whose parameters have the same names (a length with `Unit` `um`), and a
   `.cnl` `define` block whose components are the part's lumped estimate - `SPIRAL`, `MIMCAP`, `TFR`,
   `R` or `C` - with the process's thickness, conductivity and sheet resistance written out on the line.
   Write the part's files rather than exporting a schematic: `export part` turns a `SPIRAL`, `MIMCAP` or
   `TFR` into S-parameters at fixed values, and the part's parameters would then change nothing.
3. **A `Devices` entry** with `Kind` `Passive`, the part's terminals, and the generator in `Layout`. A
   placed part finds its entry by name, as a transistor's does, and is handed its own values.
4. **Its estimates**, in `part.cpart`'s `Estimates`: for each value the part's geometry sets, a `Name` (`R`, `L`
   or `C`), an `Expression` over the part's own parameters giving it in base SI (`W` and `L` in metres), and a
   `Unit` (`Ohm`, `H` or `F`). Component Parameters shows each one, marked estimated, at the placed part's values,
   so a designer sizes the part without a simulation, as the built-in TFR, MIMCAP and spiral do. Use the values
   the `.cnl` block uses: sheet resistance × `L/W`, capacitance density × `W × L`, a spiral's closed-form
   inductance.

   ```json
   "Estimates": [ { "Name": "R", "Expression": "37*L/W", "Unit": "Ohm", "Description": "37 ohm/sq times L/W." } ]
   ```

   An ordinary library cell states the same list in its `.ccell`, and `export part` carries it into the part.

A back-side via's part is drawn by the generator `PartLayouts` maps `VIAGND` to and names its pin `A`, so
LVS reads it as a ground via: its pad reaching ground is the device, not a short. A lumped estimate stays
an estimate - run the part with `model=em` on the analysis line for its drawn geometry.

Setting `Layout` back to `FET` draws the generic cell again. A smaller cell is a user's edit: flatten the
placed one and redraw it. A foundry's cells are licensed to its licensee - keep the scripts that draw them
in the kit, and share the kit only as that licence allows.

<h2 id="traps">Traps</h2>

What goes wrong, how it shows, and what to do, grouped by the step of [the method](#method) they belong to.

<h3 id="traps-1">Inventory (step 1)</h3>

- **Model handbooks publish interfaces, not models.** Parameter names, validated sizes and
  model-versus-measurement plots - no equations and no parameter values. The plots are images, not data, but
  they show how close the kit's own model comes, and that is a fair bar for a fitted one. Read off the image, a
  measured curve that agrees with the kit's measurement file to a few hundredths of a dB confirms the reading.
- **A tool kit's "model accuracy" project holds a test setup**, not simulated results: data-file names and
  bias sweeps, with nothing to compare against unless the commercial tool is run.
- **Not every size has every measurement.** Loadpull is often taken at one or two sizes, and DC at several
  temperatures at others. Choose the size to fit by its loadpull, because that is what validates it, and take
  temperature from the sizes that carry it.
- **A measurement folder mixes devices.** File names usually encode the device, its size, its variant (a
  microstrip or a coplanar test structure) and the wafer. Group the files per device and size before
  importing; a microstrip and a coplanar structure of one size are different reference planes.

<h3 id="traps-3">Layers, stackup and materials (step 3)</h3>

- **Rule numbers often encode a stream number**, which is not a layer name. Take layer names and stream
  numbers from the manual's layer table only.
- **One layer, two thicknesses.** A process may offer the same metal at two thicknesses as an option. The
  option's rules are `Conditional`; the stackup describes the one the design uses.
- **Optional layers.** A layer table may mark layers optional; rules on them apply only with the option.
- **The MMIC generators take their layers by role**, not by name: the base metal is the capacitor's bottom
  plate (else the lowest signal conductor), and the bridge metal is the conductor a via joins to it from ABOVE.
  A level the generators cannot place - an ohmic level under the first metal - is kept in the stackup as it is;
  merging it into a metal, or dropping a film, to suit a generator makes the stackup wrong for every solve.
  When a part has no layer, its generated cell says it was drawn on the shipped GaAs process's numbers.
- **A capacitor whose top-plate metal is also the bridge metal.** Some processes have two metals and one via:
  the upper metal is the capacitor's top plate where it lies on the capacitor film, and an air bridge where a
  lift layer raises it. Set the upper conductor's `BridgeWithLayer` to the lift layer and `BridgeHeightDbu` to
  the clear height over the lower metal. Without it, the process has no bridge metal and the capacitor, spiral
  and air bridge are drawn on the shipped GaAs process's numbers.
- **`SheetAt: Top` is for the planar solver's capacitor gap, not for where the metal is.** The planar solver draws
  metal as a sheet of no thickness. On a capacitor's lower plate, `Top` keeps that plate's own thickness out of the gap.
  The metal still stands on the dielectric below it, and a 3D solve draws it there. So set `Top` on the lower plate's
  metal, and do not change a layer's order, thickness or `SheetAt` to correct a 3D picture. After writing the stackup,
  put a line and a capacitor in a 3D view and cut them with `render --section`: the substrate's top must be level with
  the lower metal's underside, and the capacitor's gap must be the film's thickness alone.
- **A constant in a compound unit** (a capacitance per area) has no `Unit` that names it: write it as its SI
  value with no `Unit`.

<h3 id="traps-4">Cross-check (step 4)</h3>

- **A manual rounds a dielectric thickness.** The capacitance density it states will not match ε₀·εr/t at the
  rounded thickness. Add the density as a `Stated` value; if a stack file gives a thickness that reproduces
  it, prefer that and say so in `Sources`.
- **A metal's conductivity disagrees with its sheet resistance.** Sheet resistance is per square, thickness is
  per film, and 1/(σ·t) should match the stated sheet resistance within a few percent for an evaporated or
  plated metal. A larger difference usually means the thickness in one document is a different stack (with or
  without a plating or seed layer).
- **Two documents give one film two thicknesses.** A handbook's table for one structure may list a dielectric
  thicker than the manual's capacitor dielectric: often a different film of the same material. Check which
  layer each table is about before treating it as a disagreement.

<h3 id="traps-5">Design rules (step 5)</h3>

- **`MinArea`'s `ValueDbu` is in square database units.** At 1 nm per unit, 1 um² is 1000000.
- ***min*, *max* and *fixed* share one column.** The column decides the rule's kind, not the wording of its
  description. A *fixed* dimension is a minimum and a maximum at one value.
- **Prose rules** ("must overlap", "forbidden without", "fingers are fed from one side") are either a
  `MustBeEmpty` rule on a derived region or a `Prose` unchecked rule a device's layout enforces.
- **Length is the longer side.** `MinLength` and `MaxLength` measure each polygon's longer side. A resistor
  shorter than it is wide has its current-carrying length on the short side, and its length rule then measures
  its width. Where that can happen, keep the rule unchecked or measure a region whose long side is the length.
- **A maximum enclosure measures the whole enclosing polygon.** `MaxEnclosure` from a metal to a via fails
  wherever the metal runs on as a line. Use it where the enclosing layer is drawn only around the enclosed one,
  such as a pad layer or an opening.
- **Rules qualified "except ..." are about the exception.** A rule checked without its exception reports every
  excepted device. If the exception has a layer of its own, subtract it from the region; if it does not, the
  rule is `Conditional`.
- **Rules stated in one direction only** ("in X-direction") have no rule kind; keep them `NoRuleKind`.
- **A rule written as a region still needs `Layer`.** The region is what is measured; `Layer` is where its
  violations are marked. Left out it reads as layer (0,0), and `check` warns once per rule - a deck of a hundred
  region rules with no `Layer` fills the whole of `check`'s answer with that one warning.
- **Check every rule against a layout that breaks it.** A rule whose region names a layer the design never
  draws, or a two-region rule with its regions swapped, checks nothing and reports nothing.
- **A DRC deck is a cross-check, not the source.** A tool's deck restates the rules in its own language and
  often adds checks the manual does not state, or merges two rows into one check. Write rules from the
  manual's tables and use the deck to catch a misread value.

<h3 id="traps-7">Devices (step 7)</h3>

*Before fitting*

- **`check` passing does not mean every part runs.** It reads a kit's models; it does not simulate each. Run each part once
  at its defaults, and once with a size stated equal to its default: the two answers must agree.
- **Validated sizes are a range, not a suggestion.** A fitted model used outside them is an extrapolation;
  record the range in the device's parameters so `check` flags an instance outside it.
- **Bias at the instrument is not bias at the device.** Measurement files may record the bias at the source,
  not at the device's terminals. Model Composer records where each data set's bias was measured; set it before
  fitting.
- **The reference plane is stated per file.** A loadpull or S-parameter file says where its plane is (at the
  device, or at the probe tips with pads). Two files with different planes are not comparable until one is
  moved; check the header of each before fitting or validating.
- **A file's own reference plane can disagree with the kit's measurement notes.** A loadpull header may say the
  device while the kit documents a probe-tip plane with a short feed line each side. The kit's note wins. A
  sweep at a strongly mismatched load shows which is right: its small-signal gain is off by decibels at the
  wrong plane. State it as `ReferencePlane` `probe`, with each feed line as a `TwoPorts` pad.
- **Data sets from different wafers differ in threshold.** A loadpull taken on one wafer at a stated quiescent
  current, and DC and S-parameters from another, disagree at the same gate voltage. Bias the model for the
  loadpull's quiescent current with `LargeSignal.IdQuiescent`; validation reports the gate voltage it found.
- **A file's header can disagree with its name** about the bias or the quiescent current. Read both; the
  header of the data block is usually the measured value.

*Fitting*

- **A multi-bias S grid that stops short of forward gate conduction has no cold forward point.** The cold-FET
  network fit refuses, and the multi-bias fit cannot separate the source and drain resistances from the
  channel; it reports them poorly determined or at zero. The DC on-resistance extrapolated to full gate drive
  bounds their sum, never their split. A network left there moves the error into the charges. The drain pad takes
  the whole pinched-off output capacitance, and the intrinsic Cds goes negative wherever the channel conducts,
  most at the gm peak, and by hundreds of fF at Vds = 0. `model explain` marks a value on its bound, locked or
  not. Lock Rs and Rd to other evidence and give Ls a floor above zero before fitting the charges (see
  [Pitfalls in a fit](model-data.html#pitfalls), `reference model-data`).
- **S on a few drain voltages leaves the charges free between them.** Read the report's C–V plots against Vds,
  `Cm` included, before publishing: a swing between two measured voltages is the fit, not the device. An ANN
  charge also varies with its seed; fit two or three and keep the one the report's Charge section favours.
- **DC that stops below gate turn-on leaves the gate diode unseen.** An ANN gate current is continued linearly
  past its data, which turns the diode into a weak resistor. Fit `Ig` with the `Diode` equation
  (`Steps.Current.Settings.Ig`: `{"Method": "Equation", "Template": "Diode"}`), and compare the gate current in
  the loadpull files: it is the first quantity to show a diode the data never reached.
- **DC and S that stop below the drain swing** leave the high-voltage half of a large-signal swing
  extrapolated. Kits commonly measure to a little above the supply, while a class-AB swing reaches about twice
  it. The default extrapolation adds a conductance that grows with distance from the data, which keeps Newton
  near the data. At the top of such a swing it draws amperes the device does not, so output power and
  efficiency come out low and the drain current rises too fast with drive. Set
  `Steps.Current.Settings.Extrapolation` to `Tangent` and export again: the current then continues along its
  slope. A large drain swing at 1 GHz with fixed gate bias shows the difference in one harmonic-balance run.
- **DC transconductance is not RF transconductance.** When the model's S21 is high and its S22 large at the
  operating bias across the whole band, the DC currents carry a dispersion the RF does not have. A `Dispersion`
  fit addresses it, but under drive it needs the `Tangent` extrapolation too: the slow term follows the average
  of `IdDC − IdRF`, so a wall in `IdRF` shifts the whole waveform. Check that its harmonic-balance runs converge
  at every drive.
- **Sizes of one width cannot separate the width rules.** With two finger counts at one unit width only,
  `perFinger` and `perPeriphery` predict the same thing, and `model scale` reports a tie and keeps the current
  rule. A size of another width settles it; without one, the rule for `W` is an assumption, and the device's
  `Description` should say so.
- **A rule chosen by cost alone can scale the wrong way.** State the source and drain resistances
  `perPeripheryInverse` and the gate resistance `perWidthPerFingerInverse` in `Network.Fit.StatedRules`, and let the
  fit choose the rest. A drain resistance left to the cost can come out `perFinger` and halve a large device's
  linear current ([Families of sizes](model-data.html#pitfalls), `reference model-data`).
- **Narrow fingers carry more current per drawn width.** Compare the sizes' measured current per millimetre at one
  moderate bias; when it falls as the unit width grows, state `BasePeriphery.WidthOffset`. The family's current fit
  reports the offset its sizes follow.
- **An isothermal model has a negative output conductance where the DC data self-heats**, and its |S22| exceeds 1 at
  the bottom of the band there. Fit `IdRF` (`Steps.Current.Settings.Dispersion`, with `Tangent` extrapolation) so the
  RF current follows the S data's own slopes, or give the model self-heating; then check the power sweeps.
- **A per-size network fit that is poorly determined poisons the rule choice.** A resistance at its bound at one
  size (zero, for lack of a cold forward point) reads as a rule nothing explains. Lock it to the same evidence
  at every size, or leave that value out of the choice by tying it.

*Validating*

- **Choose the model before looking at the loadpull.** When two fits differ, pick between them on the fit
  data's own reports (network cost, current RMS, held-out DC), then validate the one chosen. A choice made by
  looking at the held-out data makes it fit data.
- **Loadpull files state harmonic loads.** A power sweep at a load that is not 50 Ω usually also states the
  second-harmonic source and load. A comparison that leaves those at 50 Ω compares a different circuit.
- **A loadpull file states the harmonics it controlled.** Validation terminates the ones it does not state with
  a short; a comparison past the first few harmonics is only as good as that assumption.
- **Gate current turns positive at high drive.** Near compression the gate conducts forward, and a power
  sweep's input current changes sign. A model fitted without the gate diode follows gain and power until that
  point and then departs from both.
- **VSWR between two near-open reflections is ill-conditioned.** At low frequency a transistor's input is close
  to |Γ| = 1, and a fraction of a degree reads as a large VSWR. Compare reflections at the operating frequency
  and its harmonics.
- **Never conjugate a stated termination to make the gain agree.** A small-signal gain that misses by
  decibels at a mismatched load is almost always the plane (see *Before fitting*); validation says so when it
  sees it. A load written as its conjugate agrees by accident at one point and is a different circuit
  everywhere else.
- **An exclusion names a point by its id**: in a multi-bias MDIF file `<source>#<line>`, the source as the data
  set lists it and the line its block begins on, with `:<row>` added for a row of a DC block. `model
  noun=explain` reports an exclusion that names no point, with an id of that set to copy the form from.
- **Compare with the kit's own model as well as with the measurement.** Where both miss the same way, the data
  does not hold what is missing. Hold output power at compression to 0.25 dB of the measurement, and accept a
  larger miss only where the kit's own model misses by as much.

<h3 id="traps-8">Publishing and designing (steps 8 and 9)</h3>

- **Open the kit's `README` with whose it is.** Give the full name and revision of the original kit, the confidentiality
  marking its manual carries, in the manual's own words, and that a user must be licensed for the original kit to use
  this one. Put it in the kit's own folder, so it goes wherever the kit does.
- **Ask `find` how a part is placed.** `find path=<workspace> parts=<word>` gives the `CellRef` and glyph to write on
  the schematic's component.
- **Draw every device once, in a design.** Put all of the kit's parts on one schematic, create its layout from it
  (`new layout --from-schematic`), run DRC, and look at a picture. Headless, a kit's cells draw only when the kit is
  allowed: `--trust-kit <kit>` on the command, or on `serve` when the MCP server starts.
- **Wrong keys in a `.csym` are ignored.** A pin is `Name`, `LocalX` and `LocalY`. Pins with other keys all land at the
  origin. `check` names the keys it does not know.
- **A report's load-pull impedance may be at the probe, not the device.** Add the feed lines the report states. Judge
  output power and current first, gain last.
- **The validated sizes of the layout generator are the model's.** The generator draws any `N` and `W`;
  outside the device's parameter range `check` reports the placed instance, and the model there is an
  extrapolation.
- **A pin on the first shape of a terminal is right only by accident.** Where a foundry cell marks a terminal
  with several shapes, the shape that comes first can be a pad at one size and a finger arm at another. The
  arm reaches the same outer edge, so a pin placed on it faces the right way but sits off-centre and is too
  narrow. A small cell gives no sign of it. Check every pin against its pad at the smallest, a middle and the
  largest validated finger count: the pin's centre and width match the pad's edge.
- **A rule that fails the process's own cell is usually transcribed too broadly.** Run `check` on a layout holding every
  device and passive at several sizes, then count the errors by rule. Read that rule again: an exception for the inside
  of a device or a capacitor belongs in its region, and "parallel check only" is `ParallelEdgesOnly`. When the cells use a
  smaller value than the table states, give them a second rule with their value. Errors at an unconnected pin edge clear
  once metal meets it: leave those.
- **Run DRC on each generated device in a design on the kit.** The generators read the `MinWidth`,
  `MinLength` and `MinEnclosure` rules between their own layers; a process's region rules about a device (what
  a backside via must sit under, what a gate must not cross) are not read, and a device that breaks one is
  reported there.
- **An impedance is a complex expression**: `25 + j*19` or `complex(25, 19)` (`reference expressions`).
- **A kit with no published device adds only its technology** to a new workspace: there is no part library to
  reference yet. Publish, then add the kit again.
