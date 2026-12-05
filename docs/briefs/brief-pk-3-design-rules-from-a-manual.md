# Brief PK-3 — design rules as a manual states them

**Series:** PK (`brief-pk-0-overview.md`) · **Tag:** `R-pk3-n` · **Depends on:** PK-1

## Why

A compound-semiconductor design manual states its rules as numbered table rows: a description, a
value, and a column saying *min*, *max* or *fixed*, interleaved with prose rules ("must overlap",
"forbidden without", "fingers are fed from one side"). `DrcRuleKind` today measures minimum width,
spacing, separation, enclosure, overlap, notch, area and perimeter, plus density, antenna ratio and
must-be-empty, over regions built by the layer-expression grammar. How many of a manual's rules that
covers is unknown, and a rule that fits none of them has nowhere to go but PK-1's `UncheckedRules`.

## Scope

### R-pk3-1 — Classify first, build second

Classify every rule of the invented manual (R-pk1-5, extended with a realistic spread of rule shapes)
into: expressible today; expressible with a new kind; expressible with a new region operator;
unexpressible (`NoRuleKind`, `Conditional`, `Prose`, `NotGeometric`). Do the same privately on the real
processes and record only the **counts by class** in the owner's private notes (S1). Report the counts
before writing code: the kinds to add are the ones that move the most rules out of `UncheckedRules`.

Shapes to expect, and the likely mapping:

| Manual says | Likely expression |
|---|---|
| X width min / spacing min / enclosed by Y min | today's kinds |
| X width **max**, X length **max** | new `MaxWidth`/`MaxLength`, or `MustBeEmpty` on an oversize selection |
| X dimension **fixed** | `MinWidth` and `MaxWidth` at one value, reported as one rule |
| X must overlap Y | `MustBeEmpty` of `X not Y` (or of the unmatched part) |
| X forbidden on Y without Z | `MustBeEmpty` of `X and Y not Z` |
| rule applies only with an optional layer or option | `Conditional`: kept unchecked, unless the option is a technology constant the region can test |
| "fingers are fed from one side", fixed device shapes | `Prose`: enforced by the device PCell (PK-6), listed unchecked here |

### R-pk3-2 — The kinds that the count justifies

Add only those. Each new kind gets the measurement's definition in its XML doc (it is what
`reference technology` serves), one engine implementation, and one test layout that violates it once.

### R-pk3-3 — Unchecked is reported, never silent

A DRC run on a technology with `UncheckedRules` ends its report with "N rules not checked", listing them
by `Name` and `Reason`, in the Messages panel and in `check`/DRC output alike. A clean DRC run must not
read as "the layout meets the process's rules" when some were not checked.

### R-pk3-4 — LVS recognition for the process's devices

`DeviceRules` for a FET (gate over an active region between two ohmic contacts), a Schottky or PN diode
where the process has one, TFR and MIM, on the invented process. Recognition of the FET's finger count
and unit width, so LVS can compare them with the schematic's parameters.

## Out of scope

The FET PCell (PK-6) — but its artwork is the main client of this phase's rules, so write the device
rules with it in mind.

## Gates

- **R-pk3-5** — the invented manual's rules: every one either has a test layout DRC catches or is in
  `UncheckedRules`, and the counts by class are recorded in `src/Design/RESOLVED.md` for the invented
  manual only.
- **R-pk3-6** — a DRC run on the invented process reports its unchecked rules by name.
- **R-pk3-7** — LVS recognises a hand-drawn invented FET with its finger count and unit width.

## When done

`reference process-kits`: how to turn a rule row into a `DrcRule` (one worked example per class) and
the traps found (e.g. the *min/max/fixed* column decides the kind, not the description's wording;
rule numbers often encode the stream layer number, which is not a layer *name*).
