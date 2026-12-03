# BST-5 — defaults, panel, docs and an example (build)

Series overview: `brief-bst-0-overview.md`. After BST-2. Also after BST-3 and BST-4 if they were built. Read
`brief-pcm-9-defaults-and-docs.md` and `RESOLVED.md` §PCM-9, which this follows step for step.

## Why

Brief 2 ships the merge with its engine default off. A setting nobody turns on helps nobody, and turning it on changes
the results of every existing design with a stacked line. This brief makes that decision on evidence, and makes it
visible.

## Requirements

- **R-bst5-1 — The every-example table.** `tools/PcmBandSpike --pcm9 examples`, extended with the merge. For every
  shipped planar setup, report:
  - with the merge off and on: N, the band's element count, and how many positions each veto reason cut back
    (R-bst2-8);
  - for those it changes, S at the setup's top frequency, with the VSWR and |ΔS| between off and on.

  The examples with Metal1-Metal2 posts (the MMIC spirals, MMIC Component Ports) are the ones expected to move. A move
  needs BST-1's or BST-2's measurement behind it.
- **R-bst5-2 — The product default** (`EmSetupModel.DefaultPlanarMesh`). Recommend on R-bst5-1's table. **The owner
  decides.** If on:
  - a `.cem` omits the key at on and writes `StackedConductors: false` explicitly;
  - `EmSnpProvenance.MeshHash` marks the old results stale only where the merge acts, as PCM-9 did for Band.
- **R-bst5-3 — The panel.** One row under **Surface mesh**, beside Stacked regions, worded for what the metal IS, as
  `CurrentModel` is.
  - The mesh summary below it counts merged regions and joints, and the band's cut-backs by reason.
  - Follow the panel's rules: no controls that shift, no explanatory text under a readout.
  - Checked with `tools/UiSnapshot`, and the PNGs listed in the completion note.
- **R-bst5-4 — CLI and MCP.** `circuitrf em --mesh StackedConductors=…`, `explain` reporting it, and the em-setup
  reference listing the key.
- **R-bst5-5 — Docs.** The planar mesh section of the user page (`docs/user/src/reference/mom-engine.md` and the EM setup
  page) says:
  - what a via-stacked conductor is meshed as;
  - where the two-level model is kept;
  - which vias are walls (with BST-3's rule, if built);
  - that films are meshed by the band (if BST-4 is built).

  Regenerate each edited page at once with DocGen `--page`.
- **R-bst5-6 — An example.** A stacked variant of the `MMIC Wilkinson` cell: BST-1's F3, with its ground pads and round
  backside vias, as a second layout cell in that workspace, plus a planar EM setup. Its README states:
  - the Band-on and Band-off N;
  - the merge-on and merge-off N;
  - S against the shipped circuit model.

  It follows the example rules: no unconnected ground symbols, no results shipped.
- **R-bst5-7 — A reply for the discussion, drafted and not posted.** What now meshes as drawn, what still steps aside and
  why, and how to compare against Staircase. Written in the product's terms, naming no other tool.

## Gates

- The table is in RESOLVED.
- The default is the owner's recorded decision.
- The panel PNGs have been looked at.
- The example runs from File ▸ New ▸ Examples and matches its README.
- The edited user pages are regenerated.

## Deliverables

`src/Engine/Mom/RESOLVED.md` §BST-5 (the table), `src/Ui/Layout/Em/RESOLVED.md` §BST-5 (the panel), the example, and the
draft reply in the completion note.
