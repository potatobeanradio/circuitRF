# MC-FAM — one scalable FET fitted to every size at once

**Tag:** `R-mcfam-<n>`. One brief, four phases; no series overview. **Depends on:** MC-CG (common-gate data, the
S-domain charge fit), PK-6 (unit-width scaling, `model scale`, the FET PCell).

**Status (2026-12-05): not started.**

Read:
- `src/Design/Modeling/PeripheryScalingFit.cs`' header — how a family is assembled today: each size fitted as its own
  `.cmc`, then each network variable given the rule (`PeripheryScaling`) that best carries the base size's value to the
  others'; the core scales with N·W by construction;
- `src/Design/Modeling/Passive/FamilyFit.cs`' header — the passive family fit this brief's joint step follows: per-size
  fits as starts, laws of the geometry, one joint refinement against every size's S, a held-out size;
- `src/Design/Modeling/NetworkFit.cs` (`NetworkFitProblem`: the cold terms, the flatness term, `FitPoint.Converted`) and
  `NetworkFitSettings.cs` (`PinchOffCds`);
- `src/Design/Modeling/ChargeSFit.cs` (equation charges fitted to S as measured, through the network) and
  `CurrentFit.cs` (the current step, `IdFloor`, `Symmetry`);
- `src/Design/Modeling/ModelValidation.cs` and `model validate <size.cmc> --model <family.cmodel>`;
- `docs/user/src/reference/model-composer.md#common-gate` (the switch list) and `src/Design/RESOLVED.md` § MC-CG.

## Why

A process declares each transistor family — the switch FET among them — as **one** model scalable in finger count N
and unit gate width W, validated at a handful of measured sizes. Model Composer builds such a family from separately
fitted sizes: `model scale` reads each size's fitted network and picks, per variable, the rule that carries the base
size's value to the others.

That works when each size's network is well determined on its own. It fails when it is not, and a switch is the
clearest case. Its data is common gate, behind a large gate-bias resistor, with every S point at Vds = 0: the gate is
invisible at RF, Cgs and Cgd are seen only in series, the feed inductances and the drain–source capacitance trade
against each other wherever no resonance falls in the band, and the DC sweep steps past the linear region. Each size
then fits its S well with network values that wander between sizes for no physical reason — a source resistance that
rises and falls with no trend in periphery, a drain capacitance anywhere from zero to several times the pads' — and
`model scale` finds no rule within 25 % for most variables. A family assembled from those values is wrong at every size
but the base.

The sizes' data, taken together, does determine the family: what is ambiguous at one size is fixed by the trend across
seven. The missing piece is a fit that sees all the sizes at once.

## Scope

### Phase 1 — A document over several sizes

**R-mcfam-1.** A `.cmc` whose data sets carry their size. Each data set gains `Fingers` and `UnitWidth` conditions
(absent: the document's N0 × W0, so every existing document reads as today). The document's N0 × W0 stays the base the
model is written at. Import takes them as conditions (`--condition Fingers=4 --condition UnitWidth=75um`) and from a
pattern (`{n}`, `{w:um}`), as a passive block's geometry is taken today.

**R-mcfam-2.** Each step works through a size-aware view: a data set's points are the device at its own N × W, and the
network the fit embeds them in is the network's variables scaled from the base by their rules. Nothing else in a step
changes for a document whose data sets are all at the base size.

### Phase 2 — The joint network fit

**R-mcfam-3.** The network step fits **one** set of base values and one rule per variable against every size's cold
points (and active points, for `MultiBias`), each size's terms weighted equally however many points it has. The rules
come from `PeripheryScaling`; a variable's rule is either stated (`"Scaling"` in its variable, as today) or chosen:
fitted under each candidate rule with the others held, keeping the candidate that lowers the joint cost most, ties
going to the simpler rule (`fixed`, then the per-finger rules, then the periphery rules). The result records, per
variable, the chosen rule, the cost of the next one and whether the sizes could tell them apart, in `model scale`'s
words.

**R-mcfam-4.** Starts: each size fitted alone first (as today, with its own repeats), and the joint fit started from
the base size's values and from the per-size values' geometric mean under the stock rules; the better wins. A joint fit
never ends worse than the best per-size network carried to the other sizes by `model scale`: when it would, the
result says so and keeps that one.

### Phase 3 — Currents and charges across sizes

**R-mcfam-5.** The current step fits the base device to every size's DC at once, each size's currents divided by its
periphery ratio (N·W)/(N0·W0), with the `IdFloor` and `Symmetry` settings as today. A size whose normalised currents
disagree with the others' beyond the fit's own residual is named in the report: the core's periphery scaling is the
model's assumption, and this is where it shows.

**R-mcfam-6.** The S-domain charge fit (`ChargeSFit`) and the extracted-capacitance charge fit take every size's
points, each embedded in its own scaled network. A name both charges use stays one value across sizes.

**R-mcfam-7.** An on-state conductance target. Where a set holds S at Vds = 0 with the channel on, its lowest-frequency
two-port gives the small-signal resistance through the device; the current fit gains it as a derivative target at that
bias (`Current.Settings.SConductance: true`), weighted as one DC point per bias. A DC sweep whose Vds step is wider than
the linear region leaves the slope at Vds = 0 to the fit's guess, and the S sees it directly: a wrong guess shows as a
constant resistance offset in every on-state S point, at every frequency.

### Phase 4 — Held-out size, validation, export

**R-mcfam-8.** As `FamilyFit`: one size is held out (the middle one, or the one named) and predicted by the family; it
trains nothing, and its validation is the family's figure of merit.

**R-mcfam-9.** `model validate` on a multi-size document validates the family at every size, one block per size, and a
summary row per size (DC, each S set, and the held-out mark). `model report` gains the same table.

**R-mcfam-10.** Export writes one `.cmodel` at the base size with every rule, exactly as a `model scale` family is
written today; a device entry naming it places any N × W, and the FET PCell draws it (PK-6 R-pk6-3).

## Gates

- **(a) Joint recovery.** An invented switch family, seven sizes from a truth model with known rules, measured common
  gate behind 15 kΩ with 1e-4 noise on S: the per-size fits, run as today, give network values that `model scale` cannot
  explain within 25 % (the gap reproduced); the joint fit recovers every base value within 5 % and every rule exactly,
  and the held-out size validates within the MC-CG tolerances.
- **(b) No change for one size.** Every existing Model Composer test passes unchanged; a document with one size fits to
  the same values, bit for bit.
- **(c) R-mcfam-7.** A synthetic switch whose DC steps past its linear region: without the target the fitted on-state
  resistance is off by more than 10 %; with it, within 1 %.
- **Privately:** both processes' switch families fitted jointly and validated at all seven sizes each, against the
  best per-size fits (the owner's notes hold that table); the family is acceptable when no size is worse than twice its
  per-size score.

## When done

`docs/user/src/reference/model-composer.md`: a multi-size document, the joint fit, the held-out size; the switch list
loses the per-size workarounds the joint fit makes unnecessary. `src/Cli/Serve/McpServer.cs`: the family recipe.
`docs/design/model-composer.md`: the joint step beside `FamilyFit`'s.
