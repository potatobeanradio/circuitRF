---
title: AN-05 — Building a process kit from a foundry's documents
slug: app-notes/an05-process-kit-from-foundry-documents.html
doc-kind: Application Note
breadcrumb: Docs > App Notes > AN-05 A process kit from a foundry's documents
lede: A semiconductor process turned into a circuitRF process kit from what its foundry gives its customers - which parts of the delivery circuitRF uses, the steps from the design manual to a fitted and validated transistor, the check that closes each step, what the fitted transistor is and is not, and how to keep the kit private.
keywords: process kit, PDK, foundry, design manual, model handbook, measurement data, technology, .ctech, Sources, Stated, UncheckedRules, Devices, design rules, DRC, LVS, MMIC, GaAs, pHEMT, Model Composer, multi-bias MDIF, fitting, validation, loadpull, licence, private kit, application note
---

<nav class="toc">
<h2>On this page</h2>
<ol>
<li><a href="#when">When this note applies</a></li>
<li><a href="#delivery">What a delivery holds</a></li>
<li><a href="#result">What you end with</a></li>
<li><a href="#steps">The steps, and the check that closes each</a></li>
<li><a href="#transistor">What the fitted transistor is, and is not</a></li>
<li><a href="#private">Keeping a kit private</a></li>
<li><a href="#checklist">Checklist</a></li>
</ol>
</nav>

## When this note applies {#when}

You hold a foundry's documents for a process - its design manual, its model handbook and the measurements it ships
for its transistors - and you want to design on that process in circuitRF: draw MMIC passives on its stack, check
layouts against its rules, and simulate its transistors in harmonic balance and loadpull. The foundry's own kit is
written for other tools and often encrypted. You do not need it, and you do not need the foundry to repackage
anything: circuitRF builds the kit from what the documents say.

The **Process Kit** example (File ▸ New ▸ Examples ▸ Models ▸ Process Kit) is this note worked through on an invented
two-metal GaAs process. Its `delivery/` folder stands in for the foundry's delivery, and its `ExampleGaAs/` folder is
the kit built from it. The numbers below are that example's.

The method by tool call, for an AI agent or for a script, and the full list of traps, are in
[Process Kits](../reference/process-kits.html).

## What a delivery holds {#delivery}

| Part of the delivery | What it holds | What circuitRF uses |
|---|---|---|
| **Design manual** | The layer table with stream numbers; metal, dielectric and substrate thicknesses; sheet resistances; capacitance density; design rules as numbered tables | **All of it.** It is the primary source |
| **Model handbook** | Material constants; each device's terminals, instance parameters and validated sizes; plots of model against measurement | **The device interface.** A handbook publishes no model equations or parameter values, and its plots are pictures, not data |
| **Tool kits**, one per commercial tool | Readable text: a stack file, a layer file, design-rule and layout-versus-schematic decks. Opaque files: encrypted model libraries, encrypted layout generators, binary layout databases, compiled models | **The readable text only**, as a cross-check of the manual |
| **Measurement data** | DC I–V, multi-bias S-parameters, loadpull and power sweeps, intermodulation and noise, for the transistors and some passives | **The transistor measurements.** The models are fitted to them and checked against them |

The opaque files are never read, decrypted or run. Their formats are private to one tool and one kit version, and
their licence covers that tool.

## What you end with {#result}

A process kit is a folder:

| In the folder | What it is |
|---|---|
| `<process>.ctech` | The technology: layers, stack, materials, films and vias, design rules and the rules that could not be written as checks, the devices - and where every value came from |
| `fits/` | The Model Composer documents (`.cmc`) that fitted each transistor, one per measured size |
| `models/` | The fitted models (`.cmodel`) |
| `Devices/` | Each transistor published as a part: symbol, model and layout generator |

A workspace uses a kit by reference. File ▸ New Workspace…, Technology ▸ Process kit…, makes the kit's technology
the workspace's, and puts the kit's parts in the library palette under the kit's name. An existing workspace takes
the kit as it takes a PDK, through File ▸ Import ▸ PDK… or Manage Libraries ▸ Add…. A refit published to the kit
reaches every workspace that uses it.

## The steps, and the check that closes each {#steps}

Work in this order. `circuitrf check <process>.ctech` (the `check` tool, to an agent) reads the technology after every
change, and each step is done when it says so.

**1. Sort the delivery.** List every file as a document, a readable tool-kit file, a measurement file, or not used.
Give each transistor in the handbook the measurement files that belong to it. Read every note that comes with the
measurements: where each set was measured (the device, or the probe tips with pads), at what bias, and which sweeps
hold power data.

**2. Create the kit.** File ▸ New ▸ Process Kit… asks for a folder and a starting technology. Start from the shipped
technology closest to the process: the same substrate and the same number of metals. Everything it carries is replaced
in the next steps.

**3. Layers, stack, materials and films.** Open the `.ctech` and enter what the manual's layer table and stack
section say. Give each value a source: the document, section and table it was read from. *Done when* `check` reports
no errors.

**4. Cross-check.** Where the manual also states a value circuitRF can work out - a capacitor's capacitance per area,
a metal's sheet resistance - record it as a stated value, and compare every value a readable tool-kit file restates.
`check` compares each stated value with the one the stack gives, and warns with both numbers when they differ. A
disagreement is a finding: decide which document to believe, and write why in that value's source. *Done when* no
disagreement is left unexplained. In the example, 0.2 µm of εr 6.8 gives 301 pF/mm², the manual's figure, and 3 µm
of gold gives the manual's 0.0081 Ω/sq.

**5. Design rules.** Each row of the manual's rule tables becomes a design-rule check, or is kept as an **unchecked
rule** with the reason it cannot be checked: no rule kind measures it, it applies only with a process option, it is
prose, or it is not geometry. A rule is never dropped. Then draw a small layout that breaks each rule once and check
it: a rule that catches nothing is written wrong. *Done when* every rule number is a check or an unchecked rule. In the
example, 21 rules are checks and 7 are listed as unchecked; every design-rule run says so.

**6. Sources.** *Done when* `check` ends its account of the technology with every process value sourced (80 of 80 in
the example). `circuitrf explain <process>.ctech --sources` lists what is still missing one.

**7. The transistors.** In the technology, declare each device the handbook lists: its kind, terminals, instance
parameters with their validated ranges, and validated sizes. Then fit each one with Tools ▸ Model Composer…, one
measured size at a time, keeping the `.cmc` in `fits/`:

- **Data.** Import the DC I–V and the multi-bias S-parameters to fit, in the foundry's own files: the multi-bias text
  format and Touchstone sets read as they are. Import each power sweep or loadpull file as large-signal data. It is
  kept out of the fit and used only to check it. Set where each set was measured before fitting.
- **Network.** Fit the access network. Type a value the handbook states rather than fitting it, and lock it only on
  independent evidence.
- **Current and Charge.** The DC I–V must reach as far as the circuit will swing: the gate from below pinch-off to
  forward conduction, the drain to about twice its bias. The example's first fit stopped at the S-parameters' bias
  range, met every small-signal check, and read output power at compression 0.6 dB high. With I–V data out to the swing
  it reads 0.02 dB.
- **Validate** against the held-out data, at the tolerances below, then export the model to `models/`.

| Quantity | Tolerance | The example's fit |
|---|---|---|
| S11 and S22 at the measured biases | VSWR between model and data ≤ 1.2 | 1.05 at most |
| Gain | ±0.5 dB | +0.00 dB |
| Output power at compression (P3dB, or P1dB when the sweep stops short of 3 dB) | ±0.25 dB | +0.02 dB |
| PAE at compression | ±3 points | +0.16 points |

Write the result into the device's description, misses included, and the files it was fitted to and validated
against. *Done when* `check` reports every device with a model that loads and has the declared terminals.

**8. Publish.** Export to Library (File ▸ Export to Library…) publishes the model as a part under `Devices/` in the
kit, with the multi-finger FET layout generator for its artwork. *Done when* the part is in the library palette of a
workspace on the kit.

**9. Use it.** Make a workspace on the kit and design on it. A placed size outside the device's parameter ranges is
reported by `check`, because the model is then an extrapolation. Run design rules on each layout (and LVS against its schematic):
the layout generators follow the width, length and enclosure rules between their own layers, but not every region
rule a process states about a device. The example's one-stage 10 GHz amplifier passes both with no error.

## What the fitted transistor is, and is not {#transistor}

The fitted transistor is **circuitRF's model of the foundry's measured devices**. It is fitted to the measurements the
foundry ships, scaled by fingers and unit width as the handbook declares, and checked against measurements it was not
fitted to. Within its validated sizes and the range its data covers, it predicts what the device does, to the
tolerances its validation reports.

It is **not the foundry's sign-off model.** It was not made by the foundry, and it carries none of the foundry's own
corners or statistics. Where it has no data - a temperature not measured, a size outside the validated range, a bias
past the measured I–V - it extrapolates. Design on it; for a tape-out, check the design against the foundry's own
model as the foundry requires. Where both models are available and they differ, compare each with the measurement. A
miss both share is in the data, not the fit.

## Keeping a kit private {#private}

A kit built from a foundry's documents carries values from licensed documents: thicknesses, rules, device data and
fitted models. **It stays with the licensee.**

- Keep the kit in its own folder, outside any workspace you share or publish. A workspace refers to the kit by a path;
  it does not copy the kit in. A workspace sent to a colleague without the kit opens without the parts.
- The device record names the measurement files rather than holding them, so they stay where the delivery put them.
  A Model Composer document's cache (`.cmc-cache`, beside it in `fits/`) does hold what it read: treat `fits/` as
  licensed data too.
- Each person who holds the documents builds their own kit from their own copy. Sharing a kit means sharing what the
  licence covers.
- When reporting a problem with a kit, report it on an invented process, as the Process Kit example is. Its manual,
  measurements and kit are free of any real process's values, and can be sent anywhere.

## Checklist {#checklist}

- [ ] Every file in the delivery is sorted, and every measurement belongs to a device.
- [ ] Every value in the technology has a source.
- [ ] Every stated value agrees with the stack, or its source says why not.
- [ ] Every rule number is a check or an unchecked rule with its reason, and each check catches a layout that breaks it.
- [ ] Each device's fit is validated against data it was not fitted to, within the tolerances, and its description
      says how well.
- [ ] Each device is published, and a test design on the kit passes design rules and LVS.
- [ ] The kit is kept out of anything shared.
