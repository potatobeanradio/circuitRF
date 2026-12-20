# Brief VCK-8 — User documentation

**Series:** VCK-0 … VCK-8 · **Tag:** `R-vck8-<n>` · **Depends on:** VCK-1 … VCK-7, S2L-1 … S2L-5 · **Design note:**
`vacask-and-snp2le.md`
**Area:** `docs/user/src` (Solvers, the analysis reference, the CLI reference, plugins), DocGen.

## The gap

None of the series is documented for users.

## Requirements

User documentation only. **No example workspace**, no new example bench.

**R-vck8-1 — Settings ▸ Solvers.** The VACASK row: what VACASK is for in circuitRF (a second engine; shooting; periodic
noise), installing on each platform, the macOS build (what it needs, how long it takes, the copy buttons, uninstall
leaving Homebrew's packages), a copy of one's own, and Auto Convert Touchstone.

**R-vck8-2 — The analysis cards.** The Solver row and when it appears; Method and TStab on HB and oscillator; the AC
analysis; Touchstone under More; which analyses each solver runs (note §2.3's table, in user terms); what a VACASK result
notes and why (approximate translations, conversions, the phase-noise completion).

**R-vck8-3 — Export.** Generate Netlist's extra files, and `circuitrf netlist -o x.sim`, with one command line that runs the
exported deck.

**R-vck8-4 — Remote.** Running VACASK on a remote Linux host.

**R-vck8-5 — Convert to Lumped Element.** The snp2le plugin: installing it, the command, the panel, Place Result as Cell,
Convert Again, Revert to S-Parameters, Open in snp2le, Check for Updates.

**R-vck8-6 — CLI reference.** `ac`, `solver install vacask`, `netlist --dialect`, the new keys.

UI text and docs extremely brief; screenshots from UiSnapshot where a page shows a control.

## Gates

1. The pages regenerate with DocGen and every new link resolves.
2. Every key named in the docs exists in the code (the existing doc-key check, if any covers them; otherwise listed by
   hand in the brief's completion note).

## Not here

An example workspace.
