# Brief S2L-5 — Structure templates in use

**Series:** S2L-1 … S2L-6 · **Tag:** `R-s2l5-<n>` · **Depends on:** S2L-4 · **Design note:** `vacask-and-snp2le.md` §4.6
**Area:** the plugin's own repository, `circuitrf-snp2le`, cloned beside this one: `templates/` (one drawing per structure and its README, already written), `tools/`, the
plugin's placement code.

## The gap

One drawing per structure exists, each with every element the structure can have (`templates/README.md`),
but nothing picks one, removes what a fit lacks, fills it, or falls back when a fit has no template. A structure model would otherwise be drawn as an unordered netlist.

## Requirements

**R-s2l5-1 — Choosing and trimming the template.** By the structure key, `<key>.csch`, unless a variant file
`<key>_<variant>.csch` exists for the fit (today: `branchline_lossless.csch` for a branch-line fit with no arm loss),
which wins. Then every template element the fit lacks is removed, by the README's rule: a series element becomes a wire
between its two pin points (a parallel pair in series, one wire across the pair), a shunt or bridging element is
deleted. Which elements are series is the README's table, held in one place in the plugin. A lossless branch-line fit's
`Rloop` takes `R0`'s place. A fit the template does not cover (a wideband or centre-tapped inductor of more than one
segment, a line of more than two stages) falls back to the drawn netlist, and the result line says so.

**R-s2l5-2 — Filling it.** Every element's VAR set to snp2le's value for the element of the same name; every
`k_<La>_<Lb>` to its coupling. After trimming, a template element
missing from the result (one the README does not list as optional), or a result element missing from the template, is a
defect that refuses the placement naming the element (the template and the fit disagree), never a silent zero.

**R-s2l5-3 — The centre tap.** `inductor-ct`'s Pins are `end1`, `end2`, `tap`; they are numbered in the file's port order
from the port order the fit reports, so the cell's pins match the S-parameter instance's.

**R-s2l5-4 — Noiseless `Rloop`.** `Rloop` (in `branchline_lossless.csch`, or `R0` standing in for it) gets `Noise=off` (S2L-3).

**R-s2l5-5 — The owner's drawings replace the first ones** as they arrive, under the same file names, held by the same
checks. `tools/make_template_netlists.py` is kept for checking a template or adding one and is never run over a redrawn file.

## Gates

1. **Every template** extracts to exactly its netlist from the tool: elements, nets and variables (the check the first
   drawings already passed, made a test).
2. **Trimmed**: for each optional element, a fit without it, placed from the template, extracts to snp2le's netlist of
   that fit (wires and deletions leave exactly its nets).
3. **Filled and placed**: for each structure, a fit placed from its template has S equal to the plugin's own drawn
   netlist of the same fit to 1e-9.
4. **Disagreement refused**: a template with one element renamed refuses with that element's name.

## Not here

Drawing the templates by hand (the owner's).

## Status (2026-12-21)

Done, in the plugin's repository: R-s2l5-1 to R-s2l5-4 (`template.py`; the optional elements are its `OPTIONAL` table) and R-s2l5-5 (the redrawn sheets are
the ones in use, held by the gates). Gates 1 to 4 are `tests/Ui.Tests/Plugins/Snp2leTemplateTests.cs`, over 23 drawn fits and 3 past their template, from
the plugin's `tools/template_cases.py`. Detail: `src/Design/RESOLVED.md`.
