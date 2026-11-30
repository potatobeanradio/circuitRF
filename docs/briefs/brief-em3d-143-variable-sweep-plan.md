# Brief 143 — A 3D view's variable sweep is one linear range in four text boxes

**Tag:** `R-em3d143-n`
**Area:** `src/Design/Layout/Em/EmSetupPersistence.cs` (`CemThermalSweep`, ~894), `src/Design/ThreeD/C3dThermal.cs` (the sweep
checks, ~760; the pulse train's sweep test, ~903; ~942), `src/Design/Thermal/ThermalRunService.cs` (`Axes`, ~1057),
`src/Cli/ExplainThermal.cs` (~48), `src/Cli/DocumentSchema.cs` (the 3d-view topic's thermal paragraph, ~970), `src/Core/Design/Analysis.cs` (`FrequencySpec`, ~952; its `LinSpace`/`LogSpace`/
`LinearStepSpace`/`LogStepSpace`, ~1072), `src/Ui/Controls/FrequencyPlanEditor.axaml(.cs)`,
`src/Ui/ViewModels/FrequencySpecViewModel.cs`, `src/Ui/Layout/Em/EmSetupEditorViewModel.Thermal.cs` (`ThermalSweepRow`,
`SyncThermalFields`, `CommitThermal`) and the thermal page's Sweep rows in `src/Ui/Views/Layout/EmSetupEditorView.axaml`
(~1538).
Findings go in `src/Design/RESOLVED.md` (format, run) and `src/Ui/RESOLVED.md` (the page).

## The gap

A 3D view's thermal setup sweeps up to two of its variables (`C3dThermal.MaxSweepAxes`), each one linear range: a picked
variable, then **Start**, **Stop** and **Points** typed as text. Nothing else can be said. A power sweep that wants a few
chosen points (0.5, 1, 2, 5 W), a fine range near a limit and a coarse one below it, or log spacing over a decade has no
spelling, and the only way to see what will run is to run it.

The frequency of an EM setup already has the editor for exactly this: `FrequencyPlanEditor`, one card per segment, each
**Single**, **Step** or **Points**, **Lin** or **Log**, Start/Stop with a unit, a live preview, **+ Segment**, and the
segments unioned into one sorted list (`FrequencySpec` / `FrequencyPlan.Expand`). It is shared by the EM Setup panel, Export
to Library and the S-parameter analysis. A variable sweep should be the same control.

Today only thermal setups sweep a `.c3d` variable. This brief makes that sweep a plan; any later setup kind that sweeps a
`.c3d` variable takes the same record and the same control.

## What already exists to build on

- **The card.** `FrequencyPlanEditor` owns markup only; its rows and **+ Segment** belong to the host. A row binds
  `IsSinglePoint`/`IsStepMode`/`IsPointsMode`/`IsSweep`, `IsLinear`/`IsLog`, `Start|Stop|StepCoeff`, `Start|Stop|StepUnit`,
  `Start|Stop|StepPreview`, `NumPointsExpr`, the `SetMode*`/`SetKind*` commands, `RemoveCommand` and `CanRemoveSelf`. The
  only frequency-specific binding in the markup is the three unit combos' `ItemsSource`, `FrequencySpecViewModel.FreqUnits`
  (Hz…GHz). The view model's unit rescaling (`FreqUnitHelper.Rescale`) and its previews are frequency-specific.
- **The spacing.** `FrequencySpec`'s four private helpers are the one implementation of linear and log spacing, by count or
  by step (a log step is a ratio > 1). The plan's union is a `SortedSet<double>`.
- **The variable's unit.** `C3dResolution.CarriedUnit(name)` gives the one base unit a name's value is in (`W`, `metre`,
  `rad`, or null for a bare number). A VAR declared in `W` binds unit-less (it is an identity unit), so its carried unit is
  null; its declared unit is on the document's `C3dVariable.Unit`.
- **Values with units.** The thermal reader already takes a spaced unit after an expression and evaluates in base SI
  (`C3dThermal.Evaluate`: `500 mW` is 0.5), and refuses a unit that is not the quantity's (`UnitScale`).
- **The picker.** The sweep's variable is a ComboBox of the view's VARs and cell parameters (`ThermalSweepRow.Choices`,
  refreshed from `C3dEditorViewModel.ResolveDocument`). Keep it.

## Decisions made

**D1. One card, two kinds of row.** The card's markup is NOT copied. `FrequencyPlanEditor`'s three unit combos bind a
per-row `UnitChoices` instead of the static frequency list; `FrequencySpecViewModel.UnitChoices` returns `FreqUnits`, so its
three hosts draw exactly what they draw today. A new `VariableSegmentViewModel` (in `src/Ui/ViewModels`) exposes the same
members, its `UnitChoices` taken from the swept variable (D4), with no rescaling on a unit change (the coefficient stays as
typed, as a VAR's value does). If the markup cannot take both rows without a converter or an `x:DataType` it does not have
today, stop and report rather than fork the control.

**D2. The record: a plan, and the old shape kept.** `CemThermalSweep` gains `Plan`, a list of segments
`{ Mode: Single|Step|Points, Kind: Linear|Log, Start, Stop, Step, Points }` with Start/Stop/Step as expression text that may
end in a spaced unit (`500 mW`), as every thermal value may. `Start`/`Stop`/`Points` stay: a sweep with no `Plan` is one
Points/Linear segment, and **a plan that is exactly one Points/Linear segment is written in the old shape**, so every
existing `.c3d` reads and re-writes byte-identically. `Plan` is omitted when null.

**D3. One spacing.** The four spacing helpers become callable on numbers (internal-visible or a small public static in
`src/Core`, beside `FrequencySpec`) and both `FrequencySpec.Expand` and the thermal axis use them. The axis is the plan's
segments evaluated in the view's resolution, spaced, unioned, sorted ascending and de-duplicated, as a frequency plan is.

**D4. The unit choices follow the variable.** A power (carried unit `W`, or declared `W`) offers `mW`, `W`; a length the
layout units; an angle `deg`; a bare number offers only none. A unit outside the variable's family is a `check` refusal with
the thermal reader's own sentence, never a silent scale of 1.

## Requirements

- **R-em3d143-1 The record.** D2 in `CemThermalSweep`, read and written by `EmSetupPersistence`; `Unread` kept per segment.
  Documented wherever the thermal Sweep is (the `reference 3d-view` text, `src/Cli/DocumentSchema.cs` ~970;
  `docs/user/src/reference/file-formats.md` if it lists the keys; `thermal.md`).
- **R-em3d143-2 The axis.** `ThermalRunService.Axes` builds each axis from its plan (D3). The axis's unit is the variable's,
  as now (`UnitOf`). `temperature.bin`, the result cubes and the Data Display already take any value array.
- **R-em3d143-3 The checks.** `C3dThermal`'s sweep block refuses, each with the setup's name and the segment's number: an
  empty plan; a segment whose Start/Stop/Step does not read (`Unresolvable`, `ThermalQuantity.Any`, as now); Points below 1;
  a linear Step of 0 or pointing away from Stop; a log segment whose Start or Stop is not above 0, or whose step ratio is not
  above 1; a unit outside the variable's family (D4). The existing refusals stay (an undefined variable, a geometry
  variable, a duplicate axis, more than two axes, a sweep on a circuit-driven or submodel setup). The pulse train's
  "reads a swept variable" test (~903) and the other reader at ~942 read the variable name only and are unchanged.
- **R-em3d143-4 explain.** `ExplainThermal` reports each axis's segments and its expanded value count, first and last value
  in the variable's unit, so the size of a run is seen before it is started.
- **R-em3d143-5 The control.** D1. The frequency hosts' pictures do not change (gate 5).
- **R-em3d143-6 The page.** Each Sweep axis on the thermal page is the variable picker, then a `FrequencyPlanEditor` over its
  `VariableSegmentViewModel` rows, then **Remove axis**. A new axis starts with one Points/Linear segment. A segment edit
  commits on lost focus or Enter, and a mode, kind or unit change commits at once, each one undo entry through
  `CommitThermal`. Changing the variable re-derives the unit choices; a segment unit no longer in them is kept and shown,
  and `check` names it (the picker rule from `ThermalSweepRow.Choices`).
- **R-em3d143-7 Docs.** `thermal.md` gains a sentence on segments; the edited pages are regenerated (no figures).

## Gates

1. **Old files.** Every `.c3d` under `examples/` and every thermal fixture under `tests/` reads and re-writes
   byte-identically.
2. **The axis.** A plan of Single `0.5 W`, Points/Linear 1–2 W ×3 and Step/Linear 2–3 W by `500 mW` runs (dry, no solve) on
   the axis `[0.5, 1, 1.5, 2, 2.5, 3]` W; a Points/Log 0.1–10 ×3 segment is `[0.1, 1, 10]`. One test per claim.
3. **The refusals** in R-3, one assertion each, and a `mm` segment on a power VAR refused.
4. **The frequency plan is unchanged.** `FrequencySpec.Expand` returns identical arrays for the existing S-parameter and EM
   tests (they pass untouched).
5. **The pictures.** UiSnapshot of the EM Setup panel (`--cem`, and `--c3d-setup-panel` on a driven setup) and of Export to
   Library (`--export-to-library`) is pixel-identical before and after; the S-parameter analysis body has no snapshot mode,
   so its markup diff is stated in the report. UiSnapshot of a thermal setup with a two-segment power axis, the unit combo open:
   looked at, its PNG path in the report.
6. **Headless.** `check` and `explain` on a `.c3d` with a plan agree with the page; the MCP `reference 3d-view` text shows
   `Plan`.

Run the targeted test classes only (`ThermalDocumentTests`, `ThermalRunTests`, `ThermalCircuitLinkTests`,
`ThermalSmallSignalTests`, the frequency-plan and analysis-editor tests, `Firewall.Tests`), never the whole of `Ui.Tests`.

## Not in this brief

- Sweeping a variable a geometry reads (a re-mesh per point): still refused.
- A variable sweep on a driven, static or eigenmode setup: none exists yet; when one does, it takes this record and control.
- More than two axes.
