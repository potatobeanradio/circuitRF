# DOH-8 — what the package needs for a Doherty

**Status: written 2026-12-17, not started.** Series overview: `brief-doh-0-overview.md`. Needs DOH-7. Its scope is DOH-7's list of
failures plus R-doh8-1 to R-doh8-3. Coordinate with `docs/design/package-library.md` §9, whose steps overlap.

Read: `docs/design/doherty-designer.md` §8.10; `docs/design/package-library.md` §5, §7, §9, §10; `src/Core/Devices/PackageModel.cs`,
`src/Core/Packages/PackageTypes.cs`; DOH-7's report.

## Why

The tool takes the package's leads as locked segments (§8.10). Three things about them are not yet good enough for a combiner design:
the main's and the peaking device's drain leads sit side by side and their coupling is not modelled; the estimates of L and C are
known to read low against 3D; and the free area inside the package, which limits Cshunt and the decoupling parts, is not known.

## What to build

**R-doh8-1. Coupling between leads.** Mutual inductance and capacitance between neighbouring leads, estimated from the same dimension
table as the self values, in `PackageModel`'s stamp and its lumped network. `M[j,k]` and `Cm[j,k]` override them. Check against a 3D
solution of CER-780S-4 and TO-248-4, lead to lead.

**R-doh8-2. EM corrections of the lead model** (`package-library.md` §5): per type, factors from one 3D solve at default dimensions,
stored with the type, with the range they hold for. Outside it, the component says so. Start with the cutout types of §15 question 12.

**R-doh8-3. The inside and its free area.** The package's inside as a layout (`package-library.md` §4): flange, inner lead ends, cavity
or mold outline. It reports the free area left once dies are placed, so the tool can grey an arrangement that does not fit (§8.10).

**R-doh8-4. DOH-7's failures**, fixed. A test only for one that could return in silence.

## Gate

Checked once, numbers in the findings. **One permanent test**: the coupling estimate on one type, against stored 3D values (no solve in the test).

- Lead-to-lead S-parameters of CER-780S-4 and TO-248-4, the component against a 3D solve at 1, 2 and 3 GHz: complex VSWR between the two
  reflections and |ΔS| on the transmission, both reported. Targets set from the first solve and written here.
- DOH-7's workspace passes every step with no workaround.

## Added by DOH-7

- R-doh8-4 now names its list: the five items under "For DOH-8" in `brief-doh-7-spike-two-die-package.md`'s Findings.
- A whole-package 3D run is about 1.2 M unknowns (21 GB direct): plan the lead-model solves of R-doh8-2 on the package alone or a
  region round it, not the board.
