# Brief VCK-7 — Auto Convert Touchstone

**Series:** VCK-0 … VCK-8 · **Tag:** `R-vck7-<n>` · **Depends on:** VCK-3, S2L-4 · **Design note:**
`vacask-and-snp2le.md` V-6, S-6, §2.2, §5
**Area:** `src/Core/Design/Analysis.cs` (`SnpAs`), VCK-2's writers, `src/Design/Plugins/PluginHeadless.cs`, a conversion
cache under the workspace, Settings ▸ Solvers (the checkbox), `AppPreferences`, the cards' More section, `check`,
`explain`.

## The gap

VACASK has no S-parameter element, so a bench with an S-parameter block or an EM cell cannot run on it. ngspice can take
circuitRF's own fit, which carries no noise.

## Requirements

**R-vck7-1 — The key.** `SnpAs=snp2le|fit|refuse` on any analysis whose solver is external; refused with native. Absent
means `snp2le`. It is what a run reads, in the GUI, on the CLI and on another machine.

**R-vck7-2 — The checkbox.** Settings ▸ Solvers, under the VACASK row: **Auto Convert Touchstone**, ticked by default. It
decides only what a NEW card writes when its solver is set to an external one: ticked, nothing (so `snp2le`); unticked,
`SnpAs=refuse`. It never changes a saved bench. Disabled, with its state kept, when the snp2le plugin is not installed,
with the tooltip "Needs the snp2le plugin". A preference, so it is an argument wherever `src/Design` needs it.

**R-vck7-3 — `snp2le`.** Each S-parameter instance, and each EM cell run from its Touchstone, is written as snp2le's model
of its file for the solver's dialect, through the plugin's headless convert (S2L-4), never by running snp2le directly.
Options: universal, passivity enforced at 1.00, DC pin on, the file's whole band, snp2le's default order; thermal noise
on when the analysis computes noise (VCK-6's `Noise=yes` on any of them), off otherwise. A conversion that cannot carry
the noise asked for refuses the run, naming the instance and snp2le's reason.

**R-vck7-4 — The cache.** Keyed by the file's SHA-256, the snp2le version, the plugin version, the dialect and the options;
under the workspace's own cache folder, never beside the file. A second run of the same bench converts nothing; a
changed file or option converts again.

**R-vck7-5 — Reported.** One note per converted instance on the result, "<solver> ran snp2le's model of <instance> (order
n, RMS error e, σ_max s, noise: …)", and the same line in the run's messages.

**R-vck7-6 — `fit` and `refuse`.** `fit` writes circuitRF's own rational fit (today's `SpiceFit` realisation), its
resistors noiseless, labelled "circuitRF's noiseless fit of <instance>"; a noise analysis with `fit` warns that the
block contributes no noise. `refuse` refuses the run naming every S-parameter instance and the two other values.
**Without the plugin**, `snp2le` refuses with "Install the snp2le plugin, or set Touchstone to fit or refuse" — never a
silent `fit`.

**R-vck7-7 — The card.** Under More, **Touchstone**: snp2le / fit / refuse, shown when the solver is external.

**R-vck7-8 — `check`, `explain`, `netlist`.** `check` names each instance that would be converted, whether the plugin is
installed and whether a cached conversion exists; `explain --analysis` names each instance's route; `netlist --dialect
vacask` converts (or uses the cache) and writes the includes beside the deck, so the exported deck runs on its own.

## Gates

1. **Runs**: a bench with a 2-port SnP filter runs on VACASK with the plugin; its S21 against the native run within the
   conversion's reported RMS error (skip with a reason without VACASK or the plugin).
2. **Converts once**: two runs, one conversion (the cache hit recorded in the result).
3. **Refuses**: without the plugin, with the sentence; with `refuse`, naming the instance.
4. **The checkbox**: unticked, a new VACASK card writes `SnpAs=refuse`; a saved bench is untouched. UiSnapshot PNG, looked
   at.
5. **Export**: `netlist --dialect vacask` on that bench writes a deck plus include that runs with `vacask` alone.

## Status (2026-12-21)

Done. Gates in `tests/Ui.Tests/Vacask/TouchstoneConversionTests.cs`. Findings in `src/Design/RESOLVED.md`. Choices the text left open:

- An unstated `SnpAs` is `snp2le`, but a transient with `SpiceFit=yes` and no `SnpAs` keeps meaning `fit`.
- Noise on and noise off are two conversions of one file.
- A host converts with the plugin installed and allowed there. Permission is given in the window only, so a host with no display needs `SnpAs=fit` or a converted cell.
- ngspice takes the same route, its AC analysis included.

## Not here

Per-instance conversion options (convert the instance with Convert to Lumped Element instead).
