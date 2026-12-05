# Brief series PK — a process kit built from a foundry's documents

**Tag:** `R-pk<N>-n` · **Phases:** PK-1 … PK-8 · **Status:** overview agreed; every phase brief written, none started

**Goal.** A circuitRF user who holds a foundry's process documents (design manual, model handbook, the
measurement data the foundry ships with its kits) can turn them into a **process kit** circuitRF designs
with: layers, stackup, materials, design rules, MMIC passives, transistors with nonlinear models, and
the artwork for each. The foundry repackages nothing. And an AI agent driving circuitRF through its MCP
server can do the whole conversion on its own, because circuitRF tells it what to produce, how to check
it, and which traps to expect.

## What a foundry delivery holds, and what circuitRF can use of it

A compound-semiconductor foundry typically ships, per process:

| Part of the delivery | What it holds | Usable here |
|---|---|---|
| **Design manual** (PDF) | Layer table with stream numbers, sheet resistances, metal and dielectric thicknesses, capacitance density, substrate and backside data, design rules as numbered tables | **Yes** — the primary source |
| **Model handbook** (PDF) | Material constants; the device list with each device's instance parameters (finger count, unit width, temperature) and validated sizes; model-versus-measurement plots | **Partly.** It states the *interface* of every device and **no model equations or parameter values** |
| **Tool kits**, one per commercial tool | Readable text: a substrate stack file, a layer tech file, the DRC and LVS decks. Opaque: encrypted model libraries, encrypted PCell code, binary layout databases, compiled model DLLs | **The readable text only**, as a cross-check (D3) |
| **Measurement data** | DC-IV at several temperatures, multi-bias S-parameters, loadpull, OIP3 and noise for the transistors; S-parameters of resistors, diodes, vias and switches | **Yes** — the transistor models are fitted to it (D4) |

The opaque parts are not read, decrypted or executed. That is a licensing question as much as a
technical one, and a reader that tracked every tool's private format would need rework for every
foundry and every kit version. The series is built on what is *published* to the kit's licensee.

## Where the product stands today

| Needed | Today | Where |
|---|---|---|
| Layers, stream numbers, stackup, materials, films, vias | **Ships** — all of it is in `.ctech` | `TechModel.cs`, `reference technology` |
| DRC rules | **Ships** for width, spacing, separation, enclosure, overlap, notch. Rules outside those kinds have nowhere to go | `DrcRuleKind`, `DrcEngine` |
| LVS device recognition | **Ships** (`DeviceRules`) | `src/Design/Layout/Lvs` |
| MIM, TFR, spiral, octagonal spiral, airbridge, via, pads: models and artwork | **Ships**, and both read their numbers from the technology through one resolution | `MmicStackResolver`, `MmicPCells.cs`, `MmicPassiveModels.cs` |
| A starting point for a GaAs process | **Ships** — `mmic-GaAs_2LM_100um.ctech` | `src/Design/resources/technologies` |
| A nonlinear FET fitted to measurements | **Ships** — Model Composer, `.cmc` → `.cmodel`, placed as `ComposedFET`, with periphery scaling, temperature and traps | `docs/design/model-composer.md` |
| Model Composer reading a foundry's multi-bias S-parameter files | **No.** It reads Touchstone, CSV, NPY, MAT, NPZ and four loadpull formats. The MDIF-style multi-bias text format and a scalar loadpull text format are not read | `ModelCommands.FormatOf` |
| A multi-finger FET layout PCell | **No** | — |
| Importing a foundry's kit | `import pdk` reads the kit's structure, but an encrypted-model kit imports as part **names only**: nothing pinned, nothing simulates | `PdkImporter` |
| An agent learning how to build a process kit | **No.** `reference technology` gives the format; nothing gives the method or its traps | `ReferenceLibrary` |

## The decisions

**D1 — The process lives in `.ctech`.** No new file type. Everything the process description needs is
either already a `.ctech` field or an additive one (S4). One description cannot disagree with itself, and
the MMIC passives, DRC, LVS and every EM engine already read `.ctech`. What is added (PK-1):

- **`Sources`** — where each value came from: document, page, table or line. One map keyed by the
  value's JSON path, omitted when empty, so an untouched `.ctech` is byte-identical.
- **`Stated`** — the derived quantities a document states (capacitance density, a metal's sheet
  resistance), so `check` can compare them with what the stackup's own numbers give.
- **`UncheckedRules`** — every design rule that could not be expressed as a `DrcRule`, kept with its rule
  number, its text, its source and why it was not expressed. A rule is never dropped silently (S3).
- **`Devices`** — the process's active and modelled devices: kind (FET, diode, switch FET, …),
  terminals, the instance parameters the handbook declares with their validated ranges, the `.cmodel`
  that implements each, and the measurement files it was fitted to and validated against (paths, never
  data).

**D2 — A process kit is a folder the user chooses.** Building one opens a folder picker (the folder
glyph, per the picker rule). The folder holds the kit's `.ctech`, its `.cmodel` files and its `.cmc`
documents. Measurement data stays where the foundry put it and is referenced. **No process kit, and no
value from one, is ever in this repository.**

**D3 — PDFs first, the kit's readable text as a cross-check.** The manual is the authority on what the
process *is*. The readable tool files (stack file, layer tech file, DRC deck) restate much of it with
more digits and no layout loss, so every value that appears in both is compared, and a disagreement is a
finding to resolve and record in `Sources`, never a silent pick. Typical example: a manual that rounds a
capacitor dielectric to a round thickness, while the stack file's thickness and permittivity reproduce
the manual's own capacitance density.

**D4 — Transistors are fitted, not translated.** A foundry's transistor model is encrypted, compiled,
or both, and the handbook publishes no parameters. Each device family is fitted with Model Composer to
the measurements the foundry ships, scaled by fingers and unit width as the handbook declares, and
validated against the loadpull, OIP3 and noise files that were **not** used in the fit. The result is a
circuitRF model of the foundry's measured devices, not the foundry's sign-off model; the user pages say
so plainly.

**D5 — Agents discover the method through circuitRF.** The format is already served by `reference
technology`, generated from the types (D1's additions appear there with no extra work). The method — the
order of steps, which MCP tool does each, how to check each — and the trap list are an authored
reference page, `reference process-kits`, served like every other authored topic. Each phase that finds
a trap adds it there before it closes (S5).

**D6 — Validation is `check`'s.** Consistency between values — capacitance density against dielectric
thickness and permittivity, sheet resistance against thickness and conductivity, every rule naming a
layer that exists, every device naming a `.cmodel` that loads, every `Sources` key naming a value that
exists — is a validator in `src/Design` that the GUI and `check` both call, following `check`'s rule that
it owns no validation logic.

## The series rules

| Rule | What it says |
|---|---|
| **S1 — No foundry content in the repo** | No foundry or tool name, process name, device name, layer name, rule number, value, file name or measurement from any real kit — in code, tests, fixtures, docs, briefs, commit messages or `RESOLVED.md`. Tests use an invented process. Process-specific checks run outside the repo and are reported in conversation, not committed |
| **S2 — Facts, not provenance of the investigation** | Repo text states what the code does and what the formats are; it never mentions kits, PDFs or files used to find something out |
| **S3 — Nothing dropped silently** | An unexpressible rule, an unreadable file, an unfitted device, a value with no source: each is reported by `check` |
| **S4 — Additive** | Every new `.ctech` field is optional and omitted when unset; existing files read and save unchanged; no format-version bump |
| **S5 — Traps are product** | A trap found in any phase is either fixed in the product or written into `reference process-kits` before the phase closes. Generic wording only (S1) |
| **S6 — Minimal tests** | One test per claim, on the invented process |

## The phases

| Phase | Brief |
|---|---|
| PK-1 | `brief-pk-1-process-fields-and-validator.md` |
| PK-2 | `brief-pk-2-process-kit-folder.md` |
| PK-3 | `brief-pk-3-design-rules-from-a-manual.md` |
| PK-4 | `brief-pk-4-foundry-measurement-files.md` (independent of PK-1…3) |
| PK-5 | `brief-pk-5-spike-one-transistor.md` |
| PK-6 | `brief-pk-6-transistor-families-and-artwork.md` |
| PK-7 | `brief-pk-7-the-agent-path.md` |
| PK-8 | `brief-pk-8-docs-and-example.md` |


### PK-1 — The process fields of `.ctech` and their validator
`Sources`, `Stated`, `UncheckedRules`, `Devices` (D1); the `reference process-kits` page started; the consistency validator (D6) called by `check`; the
invented process as a fixture (a two-metal GaAs process derived from the shipped one, every value
sourced to an invented manual). `explain` on a `.ctech` reports a value's source.
**Gate:** the fixture round-trips byte-identically; `check` reports each planted inconsistency once.

### PK-2 — Building and using a process kit
A **Build Process Kit…** command (folder picker) and its CLI/MCP spelling — a noun on an existing verb,
not a new verb. New Workspace can start from a process kit's `.ctech`. A workspace on that technology can
place every MMIC passive and simulate it with no further setup, and run an EM setup on its stackup.
**Decision inside the phase:** whether a workspace references the kit (devices resolve from it, like a
referenced PDK) or copies its `.ctech` (like a shipped technology). Both have precedent; R47a already
treats two copies of one layer table as one technology.
**Gate:** on the invented process, MIM, TFR and spiral are placed, simulated and EM-solved from a kit
built headlessly.

### PK-3 — Design rules a manual states
Count, on the invented process and privately on real ones, which rule shapes the manual tables use that
`DrcRuleKind` cannot express (typically maximum width or length, fixed dimensions, "must overlap",
"forbidden unless", rules conditional on an option). Add the kinds that cover most rules; the rest go to
`UncheckedRules` and a DRC run reports them as **not checked**, by number. LVS `DeviceRules` for the
process's FET, diode, TFR and MIM.
**Gate:** every rule in the invented manual is either checked by a DRC test layout or listed as not
checked.

### PK-4 — Reading a foundry's measurement files
Two generic text formats into Model Composer's data step: the multi-bias format (per-bias `VAR` lines
heading AC or DC blocks) and a scalar loadpull/power-sweep format. The Data Display reads them too.
**Gate:** an invented multi-bias file imports to the same `NormalisedData` as the Touchstone set it was
written from.

### PK-5 — Spike: one transistor fitted (go/no-go)
One size of one FET family: DC-IV and multi-bias S-parameters through Model Composer, validated against
loadpull and OIP3 that were held out of the fit. The tolerances, agreed with the owner, at the loadpull's
bias and frequency:

| Quantity | Tolerance |
|---|---|
| S11 and S22, across the measured bias grid | complex VSWR between model and measurement ≤ 1.2, with \|ΔS\| beside it (root `CLAUDE.md`) |
| Gain | ±0.5 dB |
| **Output power at compression** | **±0.25 dB** — P3dB when the measured sweep reaches 3 dB of compression, else P1dB |
| PAE | ±3 points |

Input power is not a separate gate: it follows from output power and gain. A miss stops the series for
a decision rather than tuning around it.
**Gate:** the table above, measured privately; the repo records only the method.

### PK-6 — Transistor families, scaling and artwork
Every FET family the handbook declares: finger and width scaling, temperature, a switch FET; a
multi-finger FET layout PCell (airbridge-strapped and source-via variants, gate fingers and pads from
the rules), its symbol, and LVS recognition. A Schottky or PN diode where the process has one.
**Gate:** a placed FET of a size not in the fit simulates, draws within the rules, and passes LVS.

### PK-7 — The agent path
`reference process-kits`: the method step by step, by MCP tool, from "read the manual" to "validate the
transistor", and the trap list collected by PK-1 … PK-6.
**Acceptance:** a fresh agent with only the MCP server, a process's documents and its measurement data
builds that process's kit, without help. Every point where it stalls becomes a product fix or a trap
entry, and the run is repeated until it does not stall. Run privately (S1).

### PK-8 — User pages and an example
A user page for building a process kit; an example workspace on the invented process with a small
amplifier stage using the fitted invented FET (its "measurements" generated from a known model, so the
fit has a right answer).

## Traps already known (seed for `reference process-kits`)

- A manual may round a dielectric thickness. Check permittivity × ε₀ / thickness against the stated
  capacitance density and prefer the value set that reproduces it.
- Sheet resistance is per square and a thickness is per film; conductivity follows from the two and
  should match the stated material conductivity to within a few percent for an evaporated or plated gold.
- Layer tables mark some layers optional; a rule on an optional layer is conditional on the option.
- Rules state *min*, *max* and *fixed* in one column, and some rules are prose ("must overlap",
  "forbidden without"). The column decides the rule kind, not the wording of the description.
- Model handbooks list validated sizes; a fitted model used outside them is an extrapolation, and the
  `Devices` record must carry the range.
- A handbook's model-versus-measurement plots are images: useful to eyeball a fit, not data.
- Measurement files may carry the bias measured at the instrument rather than at the device. Model
  Composer records where each set's bias was measured (its D6); set it before fitting.
- A kit's "model accuracy" project in a commercial tool usually holds the test *setup* (data file names,
  bias sweeps), not simulated results.

## Decisions taken

- **Process-specific findings** (what did not fit, how good each fit was, which rules went unchecked)
  are kept in the owner's private notes file outside the repository, never here (S1).
- **PK-5's tolerances** are the table in PK-5. Compression is P3dB when the sweep reaches it, otherwise
  P1dB, measured down from the sweep's peak gain.
- **The foundry model's own simulated curves** are not used for now. If they become available as an
  export from a licensed tool, they are added as a second fitting and comparison target: they cover bias
  regions the measurements do not. Nothing in PK-4 … PK-6 may assume they exist.

## Open decision

PK-2's reference-versus-copy choice, decided in PK-2 with both measured.
