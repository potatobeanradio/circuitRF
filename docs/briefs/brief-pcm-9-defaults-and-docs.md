# PCM-9 — the default, the panel, the reference and the user page

Series overview: `brief-pcm-0-overview.md`. After PCM-5b and PCM-6 (and PCM-7, PCM-8 if built). PCM-5b is a
prerequisite, not an option: PCM-5's every-example table (`RESOLVED.md` §PCM-5) has the band too slow and too costly on
drawn boards for any default decision to rest on it. Follow
`brief-pms-7-defaults-and-docs.md` and `RESOLVED.md` §PMS-7. The shape is the same.

## Owner decisions this brief carries out (asked before starting)

1. Whether `Band` becomes the product default (`EmSetup.DefaultPlanarMesh`), on PCM-6's every-example
   table, while the engine default stays `Staircase` so every engine-side number stays reproducible.
2. What happens to `Conformal` (cut cells): kept as a choice, hidden from the panel but readable from
   `.cem`, or retired (a `.cem` naming it reads as `Band`, with a note).
3. Whether adaptive refinement (PCM-8), if built, appears in the panel or only in `.cem` and the CLI.

## Requirements

- **R-pcm9-1 — Panel.** The planar Surface mesh group's boundary-cells control offers the values the
  owner kept. The summary line reports band elements when there are any. Controls never shift when a
  value changes (reserve the space). Check with `tools/UiSnapshot`, look at the PNGs and list them.
- **R-pcm9-2 — `.cem`.** The key spelling follows PMS-7's rule. Omitted at the product default, an
  explicit non-default is written, and a file from before this series reads as it did, so its mesh is
  unchanged. The provenance hash marks a `.snp` stale exactly once when the default moves, and never
  marks an unchanged mesh stale (PMS-7 §2's lesson).
- **R-pcm9-3 — CLI and MCP reference.** `circuitrf reference em-setup` lists the value and its default.
  `explain` and `check` report band counts. `em --dry-run` reports N including band and wall bases.
- **R-pcm9-4 — User page.** `docs/user/src/reference/mom-engine.md`: a mesh section that shows the
  band on the chamfered pad and on `MCurvePCell` (figures from UiSnapshot), says what it does to N and
  to accuracy in the measured numbers from PCM-3 and PCM-6, and states the three limits that remain
  (ports on Manhattan feeds, accelerated runs if R-pcm6-5 refused, vias per PCM-7). Regenerate that one
  page's HTML after editing it (`tools/DocGen --page`, no figures). Figures wait for the series-end
  DocGen.
- **R-pcm9-5 — Stale rules.** List each line of `src/Engine/Mom/CLAUDE.md` and
  `docs/design/mom-engine.md` that the series made untrue: §4's "triangles/RWG out of scope", §6's
  curved-edge negative (still true for a staircase, no longer the last word), §3.2's "via footprints
  are hard gridlines", and §10's decision note. The owner edits `CLAUDE.md`. This brief edits the
  design note.
- **R-pcm9-6 — Reply draft.** Draft a reply to GitHub discussion 95 for the owner to approve: what
  shipped, what each of the five requested points maps to, and what remains. Do not post it.

## Gates

- The every-example table re-run at the chosen default (one solve at a time), with no example moved
  that the owner did not accept.
- One test per claim for the `.cem` round trip and the hash rule.
