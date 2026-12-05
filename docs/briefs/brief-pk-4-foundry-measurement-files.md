# Brief PK-4 — reading a foundry's measurement files

**Series:** PK (`brief-pk-0-overview.md`) · **Tag:** `R-pk4-n` · **Depends on:** nothing (parallel with PK-1…3)

## Why

The transistor models are fitted to the measurements a foundry ships (D4), and Model Composer reads
Touchstone, CSV, NPY, MAT, NPZ and four loadpull formats. Two text formats common in foundry
deliveries are read by neither Model Composer nor the Data Display:

1. **MDIF multi-bias data.** `VAR name(type)=value` lines head blocks opened by `BEGIN <kind>` (any
   case) and closed by `END`. A `%` line names the columns, with a type suffix (`vg(real)`), and `#`
   carries a Touchstone-style option line in an AC block. `ACDATA` blocks hold S-parameters per bias
   (here as `n11x n11y …` columns, magnitude and phase per the option line); DC blocks (`dciv` and
   similar) hold swept voltages and currents. One file may hold many bias points, and comment lines
   (`!`) often carry the measured currents at that bias.
2. **Scalar power-sweep loadpull files.** A `!`-comment header records frequency, reference impedances,
   source and load impedances **at the fundamental and at harmonics**, the reference plane, and a
   `! TITLES:` line naming the columns (bias voltages and currents, Pin, Pout, Gain, PAE, Psource,
   load reflection per harmonic, output efficiency). Rows are a drive sweep at one fixed load. The
   `! TITLES:` header is the one `LoadpullFiles` already sniffs to classify a `.satwave`, so the scalar
   file may already be readable by `SatwaveReader` once its extension is accepted. **Check that first**:
   a second reader for the same header would drift from the first.

## Scope

### R-pk4-1 — An MDIF reader in `src/RfCore`

Into the shapes the importers already produce: S-parameters per bias as Model Composer's normalised
form expects (`DataImport`), DC sweeps as its DC-IV form. Variables become bias axes; a column's type
suffix is honoured; unknown block kinds are skipped **and reported**, never guessed. Magnitude/phase,
real/imaginary and dB/phase all read, per the block's option line. A per-bias comment that records a
measured current is kept as metadata, not discarded.

### R-pk4-2 — The scalar loadpull file

Read into the loadpull `DataSet` the Data Display and Model Composer's validation already consume, with
each file's source and load impedances at every harmonic it states, and its reference plane. One file
is one load; a folder of them is a set of loads. If `SatwaveReader` reads it, this requirement is only
the extension and a test.

### R-pk4-3 — Wired in everywhere a measurement is taken

`ModelCommands.FormatOf`, the Data Display's file open, `import model`/`model` verb sources, and
`reference model-data` (which lists the formats an agent may hand Model Composer).

## Out of scope

Fitting anything (PK-5). Instrument-specific binary formats.

## Gates

- **R-pk4-4** — an invented MDIF file written from a Touchstone multi-bias set imports to the same
  normalised data, to machine precision, as the Touchstone set.
- **R-pk4-5** — an invented DC MDIF file imports as DC-IV with its bias axis.
- **R-pk4-6** — an invented scalar loadpull file reads with its harmonic impedances, and Pout at 3 dB
  gain compression is computed from it (the quantity PK-5 gates on).

## When done

`reference process-kits`: which files of a delivery feed which Model Composer step. Traps for the list:
bias recorded at the instrument rather than the device; a reference plane stated per file; harmonic
loads that are not 50 Ω and must be reproduced in simulation; gate current turning positive at high
drive, which a fit that ignores the gate diode cannot follow.
