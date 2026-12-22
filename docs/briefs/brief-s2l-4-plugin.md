# Brief S2L-4 — The snp2le plugin

**Series:** S2L-1 … S2L-6 · **Tag:** `R-s2l4-<n>` · **Depends on:** S2L-1, S2L-2, S2L-3 · **Design note:**
`vacask-and-snp2le.md` S-1, S-2, S-6, §4.1–§4.5, §4.7; `plugins.md` §3–§9
**Area:** the plugin's own repository, `circuitrf-snp2le` (the plugin: manifest, Python entry, `requirements.txt`, templates from S2L-5),
`plugins/index.json`, `src/Design/Plugins/PluginHostServices.cs` (the `requirements` call), `PluginPythonEnvironment.cs`,
`docs/design/plugins.md` §7, `src/Design/RESOLVED.md`.

## The gap

There is no way to turn an S-parameter block into lumped elements inside circuitRF, and nothing for Auto Convert
Touchstone (VCK-7) to call.

## Requirements

**R-s2l4-1 — Where it lives.** Its own repository, `circuitrf-snp2le`, so its releases are not among circuitRF's: a Python plugin (`run.python`), `kind: panel`,
with the instance context of S2L-1 and a headless form. **No snp2le code is copied in**: `requirements.txt` pins one
snp2le release from the package index, which installs into the plugin's environment through circuitRF's existing
mechanism (`plugins.md` §9.3). The plugin's own code is MIT.

**R-s2l4-2 — Calling snp2le.** Through its JSON result (`--format json`) when the installed snp2le has it (S2L-6,
snp2le issue #56); until then through its public Python entry point, every call into it confined to one module of the
plugin so the switch is one file. Progress from its JSON progress when available, else from the entry point's callback.

**R-s2l4-3 — Parameters and views** (note §4.3). Parameters mirror snp2le's controls: source file (from the instance), mode,
the universal options, the structure and its own options shown per structure, fit band. Views: **Fit** (the Data Display,
file against model, the S-parameters the port count calls for, magnitude and phase), **Smith**, **Values** (element, value,
tolerance where reported), **Schematic** (the cell as it will be placed). A result line: order, RMS error, σ_max, noise
state, the installed snp2le version. A fit runs as an `update`; a fit over the update deadline runs as an `action` with
Stop. A file whose noise rows are not thermal shows that warning on the result line.

**R-s2l4-4 — From snp2le's result to a cell** (note §4.5). Each element kind to its circuitRF component (`R` with
`Noise=off` where snp2le marks it noiseless, `C`, `L`, `Mutual` with `M = k·√(La·Lb)`, `IProbe` for a zero-volt sensor,
`VCCS`, `VCVS`, `CCCS`). Ports in file order, then the reference pin when the instance has one (S2L-2). Structure models
start from S2L-5's template; universal models are a `.cnl` block, drawn by circuitRF's netlist drawing, with a note on the
sheet that it is a fitted macromodel. Mutual couplings by element name.

**R-s2l4-5 — The toolbar.** **Place Result as Cell**: a cell name suggested from the file's stem, made a valid name, or the
instance's name when the stem is unusable or taken; then the replace placement of S2L-2, with `derivedFrom` filled.
**Open in snp2le**: snp2le's own window on the same file, as a separate process the plugin starts and does not track;
when snp2le supports a known export folder (S2L-6), the panel offers to read back a netlist exported there.
**Check for Updates**: R-s2l4-6. **Help**: snp2le's own documentation address.

**R-s2l4-6 — The `requirements` host call** (circuitRF side, note §4.4). `requirements {action: "check" | "upgrade",
package}`: `check` compares the plugin environment's installed version with the newest on the package index; `upgrade`
installs it through the same dry-run-then-install the shared environment uses, refusing if it would break another
plugin's requirements. It reaches the network, so it is allowed from a button only and asks first; never from an update or
a commit. In `plugins.md` §7's table, and on the CLI as `plugin host`.

**R-s2l4-7 — The headless convert.** With `mode: headless`, `commit` takes `file`, `format: vacask|ngspice|cnl`, the
options and an output path, and returns snp2le's include for that dialect (or the cell's `.cnl`), plus the fit figures.
This is what VCK-7 calls.

**R-s2l4-8 — On the vetted list.** `plugins/index.json` gains the plugin's entry, its asset a zip of the plugin's repository
attached to a release there tagged `v<version>`, with its SHA-256; the entry declares the
instance context so S2L-1's disabled item appears before install. A script beside the plugin builds the zip.

## Gates

1. **A universal model** of a 2-port filter placed over its instance and simulated natively: S against the file within
   snp2le's reported RMS error.
2. **Its noise**, with snp2le's thermal-noise option, native: the cell's port noise against kT(I − S·Sᴴ) of the cell's own S.
3. **A structure model** (`inductor-pi`) placed from its template, simulated natively against snp2le's own netlist of the
   same fit, to 1e-9.
4. **Headless**: `plugin run … --set format=vacask` writes an include that VACASK runs (skip without VACASK).
5. **The panel**, UiSnapshot PNGs looked at: fitting, a result, the noise warning.

## Not here

snp2le's fitting or its window; per-instance options for Auto Convert.
