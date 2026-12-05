# Brief PK-1 — the process fields of `.ctech`, and the validator that checks them

**Series:** PK (`brief-pk-0-overview.md` — read its decisions D1–D6 and rules S1–S6 first) ·
**Tag:** `R-pk1-n` · **Depends on:** nothing

## Why

A process kit is built by reading a foundry's documents, and almost every value in it is copied by
hand or by an agent from a table. Today a `.ctech` records the value and nothing else: not where it came
from, not what the manual said a derived quantity should come out to, not the design rules that could
not be expressed, and not the devices the process offers. So a wrong value cannot be traced, a rounded
value cannot be caught, a rule that did not fit any `DrcRuleKind` simply disappears, and nothing
connects a technology to the transistor models that belong to it.

This brief adds those four things to `.ctech` as optional fields, and extends the technology validator
so `check` reports every inconsistency between them.

## Scope

### R-pk1-1 — Four optional fields on `Technology`

All four are additive (S4): omitted when empty, so every existing `.ctech`, shipped or user-authored,
reads and saves byte-identically. No format-version bump.

**`Sources`** — `Dictionary<string, string>`: a value's path → where it came from (free text, e.g.
`"Design manual rev C, §6 table 'Metal values', row 'Metal 1'"`).

- A path names a property by its JSON name, with list elements selected by their **name**, never their
  index, so reordering a list does not move a source onto a different value:
  `Stackup.Layers[SiN].ThicknessDbu`, `Layers[Metal1].Key`, `DrcRules[M1.W.1].ValueDbu`,
  `Materials[GaAs].Epsr`, `Stated[MIM density].Value`, `Devices[FET-A].Parameters[NOF].Max`.
- The selector is the element's `Name`. Write down, in `reference technology`'s preamble, which property
  is the name for each list type; a list with no name property cannot be sourced per element, and the
  validator says so rather than guessing.
- A path may stop at an element (`Stackup.Layers[SiN]`) to source the whole element.

**`Stated`** — the values a document states that circuitRF derives from other fields, so the two can
be compared. Each entry: `Name`, `Quantity`, `Of` (the stackup entry or layer it is about), `Value`,
`Unit`, `Tolerance` (relative, optional; the validator's default per quantity otherwise). Quantities in
this brief:

| Quantity | Derived from | Default tolerance |
|---|---|---|
| `CapacitanceDensity` | ε₀ · εr / t of the named dielectric film | 2 % |
| `SheetResistance` | 1 / (σ · t) of the named conductor, or the film's own `SheetResistanceOhmPerSq` | 10 % |
| `Thickness` | the named entry's thickness | 1 % |

More quantities can be added later; an unknown `Quantity` is a `check` error listing the real ones.

**`UncheckedRules`** — design rules kept as text because no `DrcRule` expresses them. Each entry:
`Name` (the manual's rule number), `Text` (the rule as written), `Layers` (names), `Reason` (one of
`NoRuleKind`, `Conditional`, `Prose`, `NotGeometric`), `Note` (optional).

**`Devices`** — the devices the process offers that need a model beyond the MMIC passives. Each entry:

- `Name`, `Kind` (`Fet`, `SwitchFet`, `Diode`; an unknown kind is a `check` error listing the real ones),
  `Terminals` (ordered names), `Description` (optional).
- `Parameters`: `Name`, `Unit` (optional), `Default`, `Min`, `Max`, `Step` (optional; e.g. 2 for an
  even finger count), `Description`.
- `ValidatedSizes`: parameter-name → value maps, the sizes the documents say the model was validated on.
- `Model`: a `.cmodel` path relative to the `.ctech`, optional until the device is fitted (PK-5/PK-6).
- `FitData` and `ValidationData`: lists of paths (files or folders) to the measurements the model was
  fitted to and checked against. Relative to the `.ctech` when inside the kit folder, absolute otherwise,
  following `WorkspaceRefs`' rule. Paths only, never data.
- `Layout`: the PCell generator name, optional until PK-6.

### R-pk1-2 — The validator

Extend `TechValidation.Analyze` (it already feeds `check` and the GUI's technology editor), with new
entries in `TechValidation.Ids`. One problem per fault, not one per consequence.

| Id | Severity | When |
|---|---|---|
| `SourceUnresolved` | Error | a `Sources` path names no value |
| `SourceUnnamedList` | Error | a path selects by name in a list whose elements have no name |
| `StatedUnresolved` | Error | `Of` names no stackup entry or layer, or the entry lacks what the quantity needs |
| `StatedDisagrees` | **Warning** | derived and stated differ by more than the tolerance; the message gives both numbers, the difference, and the fields the derived value came from |
| `UncheckedRuleUnknownLayer` | Warning | an unchecked rule names a layer the technology lacks |
| `DeviceDuplicate`, `DeviceUnknownKind` | Error | as named |
| `DeviceParameterRange` | Error | `Min > Max`, a `Default` outside `[Min, Max]` or off `Step`, or a validated size outside the range or naming an unknown parameter |
| `DeviceModelMissing` | Error | `Model` is set and the file does not exist or does not load as a `.cmodel` |
| `DeviceModelTerminals` | Error | the `.cmodel`'s terminal count differs from `Terminals` |
| `DeviceDataMissing` | Warning | a `FitData`/`ValidationData` path does not exist (the data may be on another machine) |
| `ProcessSummary` | Info | once per technology that has any of the four fields: rules checked, rules unchecked (by reason), devices with a model, devices without one, values with a source, values without one |

`StatedDisagrees` is a **warning, not an error**, deliberately: a disagreement is a finding the author
resolves by choosing which document to believe and recording why in `Sources`, and refusing to load
would stop them looking at the very values in question.

`ProcessSummary` is what makes S3 hold: a reader of `check`'s output sees how much of the process is
actually checked without opening the file.

### R-pk1-3 — `explain` reports sources

`explain <file.ctech> --sources` lists every sourced value as `path = value ← source`, then every
**unsourced** value in the four process areas (stackup entries' thicknesses and materials, materials'
electrical properties, layer keys, DRC rule values, stated values, device parameters). Unsourced is the
useful half: it is the to-do list for whoever is building the kit. The JSON output carries the same two
lists.

### R-pk1-4 — The reference page sees the fields with no extra work

`reference technology` is generated by reflection over `Technology` (`DocumentSchema`), so the four
fields appear there once they exist. Add their XML-doc summaries with that in mind: they are what an
agent reads. Add the path grammar from R-pk1-1 to the topic's preamble.

**Do not edit `src/Cli/DocumentSchema.cs` beyond the preamble text** — it may be carrying unrelated
uncommitted work; check `git status` first and keep the edit to the one string.

### R-pk1-5 — The invented process

A test fixture `.ctech` for an invented two-metal GaAs process, derived from the shipped
`mmic-GaAs_2LM_100um.ctech` with every one of the four fields populated: sources citing an invented
"Example process design manual", two `Stated` entries that agree and one planted to disagree, three
unchecked rules (one per reason), and one FET device with an even-finger `Step`. No value, name or
rule number may resemble a real foundry's (S1). It lives with the tests, not in `resources/technologies`.
PK-8 decides whether a version of it ships as an example.

### R-pk1-6 — The method page is started

Create `docs/user/src/reference/process-kits.md` and register it as an authored reference topic
(`ReferenceLibrary.TopicNames` and the `EmbeddedResource` list in `CircuitRF.Design.csproj`), so
`reference process-kits` serves it from this phase on. Contents now: the method's outline (the phases'
user-visible steps, marked "not yet available" where they are), the four fields and when to use each,
and the **Traps** section seeded from the overview's list. Later phases extend it (S5).

## Out of scope

Building a kit folder (PK-2), new DRC rule kinds (PK-3), reading measurement files (PK-4), any fitting.
No GUI editing of the new fields: the technology editor must **preserve** them on save (it serialises
the model, so it does as long as the model holds them; R-pk1-7 proves it) but need not display them.

## Gates

Tests in `tests/Ui.Tests` (where the technology and `check` tests already live), on the invented
process only (S6 — one test per claim):

- **R-pk1-7** — the fixture round-trips byte-identically through `TechPersistence`, and a shipped
  technology still does too (the additive claim).
- **R-pk1-8** — `Analyze` on the fixture reports the planted `StatedDisagrees` once, with both numbers,
  and nothing else above Info; one test per new Id, each on a minimal mutation of the fixture.
- **R-pk1-9** — `check` on the fixture exits 0 with the warning and the summary; with a planted error it
  exits 1.
- **R-pk1-10** — `explain --sources` lists the planted unsourced value under "unsourced".
- **R-pk1-11** — `reference process-kits` serves the page; `reference technology` mentions `Sources`,
  `Stated`, `UncheckedRules` and `Devices`.

Run only those classes, plus `tests/Firewall.Tests`.

## When done

- `src/Design/RESOLVED.md`: a PK-1 entry stating what was added and any finding (facts only, S2).
- `docs/design/` gets no new note yet; PK-8 writes the design note once the series' shape is settled.
- Grep the diff for vendor, tool, process and personal names before reporting (root `CLAUDE.md`).
