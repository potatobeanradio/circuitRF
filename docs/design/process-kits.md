# Process kits — design note

A **process kit** is a semiconductor process described for circuitRF from what its foundry gives its customers: the
design manual, the model handbook, the readable text in the foundry's tool kits, and the measurement data. Layers,
stack, materials, design rules, the MMIC passives on that stack, and the transistors with fitted nonlinear models and
their artwork. The foundry repackages nothing, and an AI agent driving circuitRF through its MCP server can build a kit
on its own.

This note records the decisions as built (series PK, `docs/briefs/brief-pk-0-overview.md` … `brief-pk-8`), the format
fields they added, the validator, and the methods used to decide what to build and to accept it. The user's view is
`docs/user/src/reference/process-kits.md` (the method by tool call and the traps) and the application note AN-05; the
example is `examples/Process Kit`.

**No foundry content is in this repository** (S1): no foundry, tool, process, device or layer name, rule number,
value, file name or measurement from a real kit. Tests and the example use an invented process
(`tests/Ui.Tests/ProcessKits/InventedProcess.cs`). Process-specific findings are kept outside the repository.

## 1. The decisions as built

| | Decision | As built |
|---|---|---|
| **D1** | The process lives in `.ctech`; no new file type | Four optional fields, §2. Omitted when empty, so an untouched technology is byte-identical; no format-version bump (S4). The MMIC passives, DRC, LVS and every EM engine read the same file they always read |
| **D2** | A process kit is a folder the user chooses | `ProcessKits.Create` (`src/Design/ProcessKits/ProcessKits.cs`): `<process>.ctech`, `models/`, `fits/`, and `Devices/` once a device is published. File ▸ New ▸ Process Kit…, `circuitrf new process-kit`, MCP `create what=processKit`. Measurement data stays where the delivery put it and is referenced |
| **D3** | The manual first, the kit's readable text as a cross-check | `Stated` (§2.2) makes the cross-check a `check` warning with both numbers. Encrypted, compiled and binary parts of a tool kit are never read, decrypted or run |
| **D4** | Transistors are fitted, not translated | Model Composer, from the foundry's own measurement files (multi-bias MDIF, Touchstone sets, scalar power sweeps), validated on data held out of the fit (§6). The result is circuitRF's model of the measured devices, not the foundry's sign-off model |
| **D5** | Agents learn the method from circuitRF | `reference process-kits` serves the method and the traps; `reference technology` serves the format, generated from the types, so D1's fields appear there with no extra work |
| **D6** | Validation is `check`'s | `TechProcessValidation` (`src/Design/Layout/TechProcessValidation.cs`), called by `TechValidation`, so the application and `check` report the same findings (§3) |

## 2. The `.ctech` process fields

The types are in `src/Design/Layout/TechProcess.cs`. Every enumerated field is a **string**, as `DeviceRule`'s are: a
JSON enum throws on a member it does not know, and a typo must be one entry's `check` error listing the legal values,
not a technology that will not open.

### 2.1 `Sources`

One map from a value's **path** to the text of its source (document, section, table). A path names properties by their
JSON names, separated by dots, and selects a list element by its `Name` in brackets, never by position, so reordering a
list does not move a source onto another value: `Stackup.Layers[SiN].ThicknessDbu`, `DrcRules[M1.1].ValueDbu`,
`Devices[FET-A].Parameters[NOF].Max`. A path that stops at an element sources everything inside it. Several rules may
share one `Name` (a fixed value is a minimum and a maximum rule, §4); `DrcRules[BV.1]` then sources both.

### 2.2 `Stated`

A value a document states that circuitRF can also derive, so the two can be compared:

| `Quantity` | Derived from | Units | Default tolerance |
|---|---|---|---|
| `CapacitanceDensity` | ε₀·εr/t of the dielectric named by `Of` | `pF/mm2`, `fF/um2`, `nF/mm2`, `F/m2` | 2 % |
| `SheetResistance` | 1/(σ·t) of the conductor, or a film's own value | `Ohm/sq` (`ohm/sq`, `Ω/sq`), `mOhm/sq` | 10 % |
| `Thickness` | the stack layer's thickness | `m`, `mm`, `um`, `nm`, `A`, `mil` | 1 % |

`Tolerance` overrides the default. A disagreement is a **warning**, not an error: the file still opens while the user
decides which document to believe, and the decision is written in `Sources`.

### 2.3 `UncheckedRules`

A design rule no `DrcRule` expresses, kept as text with its `Name`, the `Layers` it concerns, an optional `Note`, and a
`Reason`: `NoRuleKind` (a measurement no rule kind makes), `Conditional` (applies only with an option or optional
layer), `Prose` (a requirement in words, often one a device's generator enforces by construction) or `NotGeometric`
(electrical, reliability or assembly guidance). **A rule is never dropped** (S3): `DrcEngine.Run` carries the list on
every result, the early returns included, and `DrcRunResult.UncheckedSentence` ends every report: the Messages panel
posts it last, and `check` reports it as `check.drc.unchecked`. A clean run never reads as "meets every rule".

### 2.4 `Devices`

The process's active devices: `Name`, `Kind` (`Fet`, `SwitchFet`, `Diode`), `Terminals` in order, `Description`,
`Parameters` (each with `Default`, `Min`, `Max`, an optional `Step` such as 2 for an even finger count, a `Unit`, and
`Instance` when the placed part spells the parameter differently: a published FET's finger count is `N`),
`ValidatedSizes`, `Model` (a `.cmodel`), `FitData` and `ValidationData` (paths, never data), `Layout` (the generator
that draws it: `FET`) and `Artwork` (the generator's layers by name and the dimensions the manual states only in
prose). Paths are relative to the `.ctech`'s folder.

## 3. The validator

`TechProcessValidation` returns findings with these codes (`TechValidation.Codes`):

| Code | Severity | When |
|---|---|---|
| `tech.process.source-unresolved` | error | a `Sources` path is malformed or names no value |
| `tech.process.source-unnamed-list` | error | a path selects by name in a list whose elements have no `Name` |
| `tech.process.stated-unresolved` | error | a stated value cannot be compared: unknown quantity or unit, a name used twice, an `Of` naming nothing, or the entry lacks what its quantity needs |
| `tech.process.stated-disagrees` | warning | the stated and derived values differ beyond the tolerance; the message gives both and the fields the derived one came from |
| `tech.process.unchecked-rule-invalid` | error | an unknown reason, or a name used twice |
| `tech.process.unchecked-rule-unknown-layer` | warning | an unchecked rule names a layer the table lacks |
| `tech.process.device-duplicate` | error | two devices with one name |
| `tech.process.device-invalid` | error | an unknown kind, no terminals, or a parameter declared twice |
| `tech.process.device-parameter-range` | error | a range, default or step inconsistent, or a validated size outside it |
| `tech.process.device-model-missing` | error | the `.cmodel` is missing or does not load |
| `tech.process.device-layout-missing` | error | no kit offers the generator `Layout` names (`DeviceDrawingCheck`) |
| `tech.process.device-layout-unchecked` | info / warning | a generator was not looked for: the kit is not allowed to run (info) or did not start (warning) |
| `tech.part-layout-missing` | warning | no kit offers the generator a `PartLayouts` entry names |
| `tech.process.device-model-terminals` | error | the device's terminal count differs from its model's |
| `tech.process.device-data-missing` | warning | a fit or validation file is missing on this machine (data is referenced, so another machine may lack it) |
| `tech.process.summary` | info | one line: rules checked and not checked by reason, devices with a model and with a layout, and *S of V process values have a source* |

The generator rules are `DeviceDrawingCheck.Run`, not `TechValidation.Analyze`: only the kit's own script can say what it
offers, and `Analyze` runs on every edit in the Technology editor, where nothing should be started.

Beyond the technology, `check` on a schematic reports a placed kit device whose plain-number parameter is outside its
range or step (`check.process-device.range`); an expression is left to elaboration. `explain <file.ctech> --sources`
lists every process value with its source, then every value without one.

## 4. Reference, not copy (PK-2, decision A)

A workspace on a kit **references** it. Both options were measured on the invented kit:

- **Referencing needed no new resolution code.** `DefaultTechRef` already accepts a path outside `tech/`, so
  `TechnologyResolver`, the MMIC substrate injection, `CnlTechnologyBinding`, `check` and `find` all read the kit's
  `.ctech` unchanged.
- **Copying breaks the devices.** A device's `Model` is relative to the `.ctech`, so a copy in `tech/` names a `models/`
  that is not there. Copying the models too would mean a refit reaches no existing design.

The kit is also a **part library**: each published device is an ordinary model-library part under `Devices/`, and the
workspace lists the kit folder as a vendor library under the kit's name. A placed device is
`vendormodel://<kit>/Devices/<device>` and resolves by name, so a moved kit is one re-add away from working, with no
schematic edited. `ProcessKits.Follow`, called where a library reference is saved, re-points a default technology
that no longer resolves at the re-added kit's `.ctech` of the same file name. A kit with no published device adds no
library (a library with no readable part is refused on every open); the workspace takes the technology alone.
`ProcessKits.IsKit`: exactly one `.ctech`, carrying process fields or sitting beside `models/` and `fits/`.

## 5. Which rule kinds to add: the coverage method (PK-3)

Classify every row of a manual's rule tables before writing code, then add only the kinds that move the most rows out
of `UncheckedRules`:

1. **Expressible today**: width, spacing, separation, enclosure and overlap minima. Most rules written in words are a
   `MustBeEmpty` on a derived region (`X must overlap Y` is `MustBeEmpty` of `X not Y`; `X forbidden on Y without Z` is
   `MustBeEmpty` of `X and Y not Z`). Width-dependent spacing ("where wider than N") is an opening,
   `interacting(M, sized(sized(M, -N/2), N/2))`, so it needed no new operator.
2. **Expressible with a new kind**: what was left was maxima, lengths and fixed values. The kinds added are `MaxWidth`,
   `MinLength`, `MaxLength` and `MaxEnclosure`. A **fixed** value is the min and max rule under one `Name`.
3. **Unexpressible**: kept unchecked with its reason (§2.3).

The invented manual's 23 rows went 8 / 7 / 8 (3 `NoRuleKind`, 2 `Conditional`, 2 `Prose`, 1 `NotGeometric`). The
same count was made privately on real manuals, and only counts by class were kept (S1).

Not added: a fixed **spacing** ("too far apart" needs a statement of which pairs count, and manuals never give one),
and direction-only enclosures ("in X"), which sit inside fixed device constructions that the generator draws.

Definitions that matter: `MaxEnclosure` grows the enclosed shape **square**, not round (round, every correct
rectangle-in-rectangle enclosure reported four corner slivers). **Length** is the longer side of the minimum-area
rectangle, the one number DRC and LVS both measure (`DeviceCandidates.MinimumAreaRectangle`); for a short, wide
resistor it measures the width, which the artwork alone cannot settle and the method page lists as a trap.

**The gate** for a rule: a small layout that breaks it once. A rule whose region names a layer never drawn, or a
two-region rule with its regions swapped, checks nothing and reports nothing.

## 6. Transistors: tolerances and scaling (PK-5, PK-6)

**Validation tolerances**, at the held-out loadpull's bias and frequency, set in a `.cmc`'s
`Steps.Validate.Settings.Tolerances`:

| Quantity | Tolerance | Key |
|---|---|---|
| S11 and S22 at the measured biases (`SBiases`, band `SBand`) | complex VSWR between model and data ≤ 1.2, \|ΔS\| beside it | `SVswr` |
| Gain | ±0.5 dB | `PowerDb` |
| Output power at compression (P3dB, else P1dB) | ±0.25 dB | `CompressionDb` (null: `PowerDb`) |
| PAE | ±3 points | `EfficiencyPoints` |

The largest S VSWR is graded only when `SVswr` is set: over a whole grid a pinched-off input sits near |Γ| = 1, where
a fraction of a degree reads as a VSWR in the hundreds. A metric with no finite tolerance is reported, not graded.

**Scaling** (`docs/design/model-composer.md` §4.3). `W` is an instance parameter of ComposedFET beside `N`; blank is
the model's `W0`, and a ratio within 1e-12 of 1 snaps to exactly 1, so every design placed before is unchanged. Each
network variable has one `PeripheryScaling` rule: `fixed`, `perFinger`, `perFingerInverse`, `perPeriphery`,
`perPeripheryInverse` or `perWidthPerFingerInverse`. The core scales with total periphery `N·W/(N0·W0)` by
construction; whether a family obeys that is a validation question (`model validate <size.cmc> --model <family>`
places the family model at that document's own size).

**Choosing the rules from data (`model scale`).** Each measured size is fitted as its own `.cmc`. `model scale` scores
every rule by the RMS of `ln(measured / predicted)` over the other sizes and writes the best. It chooses one rule per
variable from separate fits rather than refitting jointly, so the existing fits are used unchanged and the report can
say which rules the data cannot separate. A tie is detected from the factors at the measured sizes (sizes of one width
cannot tell `perFinger` from `perPeriphery`), not from equal errors. A value that is the sum of a fixed and a
per-finger part is still not expressible.

**Accuracy over size.** How to find and check the size laws, the network's structure, a switch's capacitance to ground and
a damaged sample is in the user reference, `docs/user/src/reference/process-kits.md` `#accuracy` (`reference
process-kits`). Read it before building or repairing a kit, and add general lessons there.

**Artwork.** The `FET` generator (`FetPCell`) reads a device's `Artwork` and takes every other dimension from the DRC
rules through `MmicArt` and `MmicStackResolver`, the resolution the MMIC passives use. A placed kit device is drawn by
the generator its `Devices` entry names (`SchematicLayoutPlanner`) and typed as that generator's part in LVS
(`DeviceTypes.OfSchematic`), both through `ProcessKits.DeviceOf`. The generators read width, length and enclosure rules
between their own layers; region rules about a device are not read, so a design on a kit runs DRC on each generated
device.

## 7. Accepting the method: the agent run (PK-7)

The goal of the series is that the conversion needs no expert in circuitRF. That is accepted by a run, not argued:

1. A **fresh agent**: no conversation history, no access to this repository's briefs or source. It has only the MCP
   server, one process's documents and its measurement data.
2. On a process **not used during development**, so the method meets data it was not shaped on.
3. Every tool call, stall and wrong value is recorded, along with whether `check` caught the wrong value. The record is
   kept privately (S1).
4. Each stall becomes a **product fix** (a missing capability, an unclear refusal, a reference topic that did not
   answer the question) with its own test, a **trap** on the method page, or a **method-page change**. Generic wording
   only.
5. Run again with a fresh agent. **Done when a run completes without help** and its kit passes §6's tolerances on the
   devices with data.

What the first run found, by kind (detail in `src/Design/RESOLVED.md`, PK-7; gate
`tests/Ui.Tests/ProcessKits/Pk7AgentPathTests.cs`): a format read as the wrong kind at import; a gain miss with no hint
that the reference plane was the cause; generators taking a via by position rather than by role; a capacitor's mask
and posts drawn without the technology's enclosures; a unit spelling the extraction accepted and the layout planner
refused; refusals that named the symptom and not the field to change; and one warning repeated past a tool result's
size limit.

## 8. The example (PK-8)

`examples/Process Kit` is the whole path on data anyone may redistribute: an invented two-metal GaAs process with a
short design manual, every value sourced, four stated values that agree, 21 checked and 7 unchecked rules, and one FET.
Its measurements are synthetic: circuitRF simulated a known device (an SDD inside the classic single-shell network) and
wrote DC-IV and multi-bias S-parameters as multi-bias MDIF and a 10 GHz power sweep at a non-50 Ω load with a stated
second-harmonic load as a scalar sweep file. The fit therefore has a right answer: the fitted network inductances
come back within 1 % of the device's, and the held-out sweep is met within 0.02 dB at compression. A one-stage amplifier
with MMIC passives on the published part has a layout from Update Layout from Schematic that is clean under DRC and LVS.
`tests/Ui.Tests/Examples/ProcessKitExampleAuthoring.cs` rebuilds it (`CRF_AUTHOR_PROCESS_KIT=1`), and
`ProcessKitExampleTests` holds its README's claims.

Two things the example settled:

- **The kit inside the example is a library, not a design.** The shared example gates (every design document a view
  of a cell; every `File` resolving against the workspace root) skip folders the `.cws` lists as libraries. A kit keeps
  its own layout: a Model Composer document's network beside it in `fits/`, and each published part as a folder with
  its netlist and a model named from the part's own folder.
- **A process's via may be a rectangle.** A backside via is often a fixed rectangle, which a round via cannot meet: DRC
  measures a disc as the polygon export writes, narrower across its flats than its diameter. The technology states a
  rectangular via as its default drill (the short side) and `DefaultViaSlotDbu` (the long side). The via generators
  then draw the drill as that rectangle on the via layer, a region the planar and 3D EM read as a barrel, with the pad
  grown from it by the pad's margin. Update Layout's ground via lies along its tie, and the via model takes the round
  barrel of the same perimeter. The example's BV.1 is the invented process's 20 × 40 µm, checked side by side.
