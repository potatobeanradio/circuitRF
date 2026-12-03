# circuitRF — Loadpull Simulation Post-Processor (design)

**Status:** Phase 1 (derived-field enrichment) implemented; Phase 2 (`.spl`/`.lpcwave` export) implemented
(multi-frequency; `SplWriter`/`LpcwaveWriter` in `RfCore.Loadpull`, wired into `DataExporterDialog`).

**Reads with:** `docs/design/loadpull.md` (the LP engine + Tuner), `docs/design/loadpull-contours.md`
(the `LoadpullSurface` consumer + contour rendering), `src/Engine/Loadpull/CLAUDE.md` (engine conventions,
the `V`/`INl` sign convention), `brief-7.4f` / `brief-7.5g` (the `.spl`/`.lpcwave` readers and the
`LoadpullDerivedFields` helper this post-processor reuses).

---

## 1. Why this exists

The loadpull **engine** (`LoadpullEngine`, `docs/design/loadpull.md`) runs the 2-D Γ-grid × Pin sweep and
emits a `DataSet` of **raw physics + core FOMs**: the HB spectra `V`/`INl` at the interface nodes, the
terminations `GammaLoad`/`ZLoad`, the bias `V`/`I`, and the headline FOMs it can compute cheaply from the
converged solution (`Pout` in Watts, `Gt`/`Gp` in dB, `DE`/`PAE`, `Pdc`).

A **measured** loadpull file (`.spl`/`.lpcwave`) carries additional **derived display metrics** that the
RfCore readers compute at import time via `LoadpullDerivedFields.Derive` — `Pout_dBm`, `Zin_real`/`Zin_imag`,
`AMPM`, `IRL`. The Data Display contour picker offers these for measured data. A **simulated** run lacked
them, so a simulated loadpull contour could not match a measured one (the user-reported gap).

**Principle — the engine computes physics, not display metrics.** Rather than grow the engine with
display-oriented derivations, a separate **post-processor** takes the engine's `DataSet` and adds the derived
metrics, using the *same* `LoadpullDerivedFields` math the readers use. This keeps:

- the **engine** focused on the solve (raw spectra + the FOMs that need the solver/bias it alone has),
- the **derived FOMs** in one shared place (`LoadpullDerivedFields`), identical for measured and simulated,
- the **Data Display** origin-blind: a simulated contour renders identically to a measured one,
- a clean input for **export**: the enriched `DataSet` is what a `.spl`/`.lpcwave` writer serializes.

```
                    raw + core FOMs + node provenance          enriched DataSet
  LoadpullEngine  ───────────────────────────────────▶  LoadpullPostProcessor  ───────────▶ run.npy
   (the solve)      V, INl, Iin, GammaLoad, ZLoad,          (adds Pout_dBm,           (Data Display
                    Pout(W), Gt, Gp, DE, PAE, Pdc, Bias*,    Zin_real/imag,           reads derived
                    __SrcNodeIdx, __LoadNodeIdx, __SrcZ      IRL, AMPM)               metrics directly)
                                                                   │
                                                                   ▼
                                                          SplWriter / LpcwaveWriter   (Phase 2)
                                                          (enriched DataSet → file)
```

---

## 2. What the engine emits (the post-processor's input contract)

`LoadpullEngine.BuildLoadpullDataSet` emits, over axes `{gridPoint[, pinStep]}` (+ `{node, harmonic}` for
spectra):

| Cube | Axes | Kind | Meaning |
|---|---|---|---|
| `Pout` | gridPoint, pinStep | Real | output power, **Watts** |
| `Gt`, `Gp` | gridPoint, pinStep | Real | transducer / power gain, dB |
| `DE`, `PAE` | gridPoint, pinStep | Real | efficiency (linear fraction) |
| `Pdc` | gridPoint, pinStep | Real | DC power, Watts |
| `BiasVLoad`/`BiasILoad`/`BiasVSrc`/`BiasISrc` | gridPoint, pinStep | Real | bias V/I |
| `Converged`, `IsTickle`, `PavlDbm` | gridPoint, pinStep | Real | bookkeeping / power axis |
| `GammaLoad`, `ZLoad` | gridPoint | Complex | load termination (the Γ/Z plane coordinate) |
| `StopCode` | gridPoint | Real | per-grid stop reason |
| `V`, `INl` | gridPoint, pinStep, node, harmonic | Complex | interface spectra |
| `Iin` | gridPoint, pinStep, harmonic | Complex | **source-delivered current into the DUT input node** (see §3.2) |

**New engine provenance (this work):** two rank-0 metadata cubes naming the DUT interface nodes so a
DataSet-only consumer can locate the input/output ports without re-deriving topology:

| Cube | Kind | Meaning |
|---|---|---|
| `__SrcNodeIdx` | Real (scalar) | index into the `node` axis of the **source-side DUT** node (DUT input / gate). −1 if unknown. |
| `__LoadNodeIdx` | Real (scalar) | index into the `node` axis of the **load-side DUT** node (DUT output / drain). −1 if unknown. |
| `__SrcZ` | Complex, `{gridPoint}` | the impedance the **source tuner presents at the fundamental**, per grid point — the reference plane for input return loss (see §3.3). |

`__SrcNodeIdx`/`__LoadNodeIdx` mirror `ctx.SrcIfIdx`/`ctx.LoadIfIdx` already used internally by `ComputeFoms`.
All three are `__`-prefixed (metadata: hidden from pickers, passed through `StackSweepAxis` unstacked). They
are **provenance, not a derived FOM** — the engine knows the topology and the presented source impedance;
recording them is free and avoids the post-processor guessing.

> **Name note — `__SrcZ`, not `ZSource`.** The `.spl`/`.lpcwave` importers already emit a rank-1 `{freq}`
> cube named `ZSource` (one source match per frequency), and `LoadpullSurface` reads it *assuming that
> shape*. A same-named `{gridPoint}` cube from the engine would collide and crash the surface's slicer, so
> the engine's per-grid-point source impedance is the distinct, hidden `__SrcZ`.

---

## 3. The derived fields (Phase 1)

`LoadpullPostProcessor.Enrich(DataSet ds, string group = "")` returns the same `DataSet` with these cubes
added to `group` (presence-gated — never overwrites an existing key; no-op when an input is absent):

### 3.0 Canonical field names (user-facing)

Both the post-processor (simulated) and the `.spl`/`.lpcwave` readers (measured) emit ONE canonical,
unit-suffixed name set so the display layer serves both interchangeably. There is **no bare `Pout`**
(ambiguous W vs dBm). The post-processor renames the engine's raw cubes (drops the old names via
`DataSet.RemoveFromGroup`):

| Canonical | Unit | From engine raw |
|---|---|---|
| `Pout_dBm` | dBm | `Pout` (W) → 10·log10(W)+30 |
| `Pout_W` | W | `Pout` (W) |
| `Gt_dB`, `Gp_dB` | dB | `Gt`, `Gp` |
| `Efficiency` | % | `DE` (fraction × 100) |
| `PAE` | % | `PAE` (fraction × 100) |
| `Pdc_W` | W | `Pdc` |
| `AMPM_deg` | deg | derived (spectra) |
| `IRL_dB` | dB | derived (spectra) |
| `Zin_real`, `Zin_imag` | Ω | derived (spectra) |
| `BiasVLoad`/`BiasVSrc` | V | unchanged |
| `BiasILoad`/`BiasISrc` | A | unchanged name, sign-flipped → +Idq |

The measured side maps file columns to these names in `LoadpullFomDialect.Map` (PassThrough scales — the
stored value stays in the displayed unit) and derives `Pout_W` from `Pout_dBm` in `LoadpullDerivedFields`.

### 3.1 `Pout_dBm` — output power in dBm
`Pout_dBm = 10·log10(Pout_W) + 30`, element-wise over `{gridPoint, pinStep}`. NaN where `Pout ≤ 0` or NaN.
This is the headline contour metric most users expect (the `LoadpullSurface` Γ-plane contour of saturated
output power). The engine already emits `Pout` in Watts; the surface previously converted W→dBm for display,
but a discrete `Pout_dBm` cube gives parity with the reader (which emits `Pout_dBm` natively) and a directly
selectable metric.

### 3.2 `Zin_real` / `Zin_imag` — input impedance (Ω)

`Zin` is the impedance looking **into the DUT input node**, fundamental (harmonic index 1):

```
Zin(gi,pi) = V[gi,pi, srcNode, 1] / I_in(gi,pi)
```

**The denominator is the current the source actually delivers into the DUT input node — `Iin`, NOT
`INl[srcNode]`.** This distinction is the whole correctness story:

- `INl[srcNode]` is only the **nonlinear device** current at the gate (what the FET draws). It equals the
  source-delivered current *only* when nothing but the source tuner and the FET touch the gate node.
- When the user wires passives at the gate (an input-matching network, package parasitics, a shunt), the
  source also feeds those, so `I_from_source = INl[gate] + Σ I_passive`. Dividing `V` by `INl[gate]` then
  reports the FET's **intrinsic** gate impedance — e.g. exactly the `I[1,0]=_v1/5000` SDD value (≈ 5000 Ω) —
  regardless of what is actually attached. That was the original bug (a circuit whose true input was ≈ 140 Ω
  reported `Zin ≈ 5000 Ω`).

The **engine** therefore recovers the true source-delivered current and emits it as the `Iin` cube. It does so
from the source tuner's own **branch currents** (well-conditioned, via the HB linear back-solver), not from a
node-voltage difference across the near-ideal DC-block cap:

```
Iin(gi,pi) = I_srcZport − I_choke        // two SourceTuner branch currents (LoadpullEngine.ComputeSourceInputCurrent)
```

By KCL at the gate this equals `INl[gate] + Σ I_passive`, and **reduces to `INl[gate]` in the canonical case**
(so the hero references are unchanged). See `src/Engine/Loadpull/CLAUDE.md` and the HB CLAUDE.md KCL caveat for
the derivation; `Pin_delivered` and the pursuit's auto-`Zsource = conj(Zin)` use the same `Iin`.

The post-processor consumes `Iin` (falling back to `INl[srcNode]` only when `Iin` is absent, e.g. imported
`.spl`/`.lpcwave` data), forms Γin, and hands it to the shared `LoadpullDerivedFields.Derive`, which
reconstructs `Zin = G2Z(Γin)·50`:

```
Iin(gi,pi)  = Iin[gi,pi, 1]   (engine cube)  — fall back to INl[gi,pi, srcNode, 1] if Iin absent
Zin(gi,pi)  = V[gi,pi, srcNode, 1] / Iin                  // input impedance looking INTO the DUT
Γin(gi,pi)  = Z2G( Zin / 50 )                              // 50 Ω-normalized — used ONLY to round-trip Zin
ginMag      = |Γin| ,  ginPhaseDeg = ∠Γin (deg)
```

`Zin` itself is **reference-free** (a ratio of two phasors); the 50 Ω normalization here is just the carrier
`LoadpullDerivedFields` uses to round-trip Γ→Z (`G2Z(Z2G(Zin/50))·50 = Zin` exactly), so `Zin_real`/`Zin_imag`
come out correct regardless of reference. The *reference* only matters for IRL (§3.3). Points with zero/NaN
input current → NaN (dropped downstream, same as a measured NaN).

### 3.3 `IRL_dB` — input return loss (dB), referenced to the **source impedance**

Input return loss is a **mismatch** between the DUT input and the impedance the source presents — so it MUST
be referenced to the source impedance, **not a fixed 50 Ω**. Referencing to 50 Ω is wrong whenever the source
tuner presents anything else, which is the *normal* case in a source-pull or in a loadpull-pursuit follow-on
(where the SourceTuner presents the recommended `Zsource`, e.g. `LoadpullResultZsource=MXE`). A 50 Ω-referenced
IRL would call a perfectly conjugate-matched input "poorly matched."

The reference is the engine's `__SrcZ` cube — the impedance the source tuner presents at the fundamental,
per grid point (`TunerModel.FundamentalZ`, which honours any harmonic-1 override such as the swept source-pull
point or the pursuit `Zsource`). The post-processor forms the **power-wave (Kurokawa, conjugate) reflection**
referenced to that `Zs` and converts to dB:

```
Zs(gi)      = __SrcZ[gi]
Γs(gi,pi)   = (Zin − conj(Zs)) / (Zin + Zs)               // power-wave reflection referenced to the source
IRL_dB      = 20·log10|Γs|
```

- **Power-wave / conjugate form** is the physically meaningful one for power transfer: `Γs → 0` at the
  conjugate match `Zin = Zs*` → `IRL → −∞` (a perfectly matched input). This is consistent with circuitRF's
  S-parameter engine (Kurokawa power waves) and with the pursuit, which sets `Zsource = conj(Zin)` — so at the
  operating point where `Zsource` was extracted, the input reads as fully matched, as it should.
- **Sign convention (RF-engineer / S11-style):** a good match is **negative** (−∞ ≈ perfect, 0 dB = full
  reflection, > 0 = reflection gain / active). Only the *reference* changed in this work; the sign did not.
- **Back-compatible / graceful fallback:** the value is passed to `LoadpullDerivedFields.Derive` as its
  `reflDb` input (its highest-priority IRL source: stored dB → stored linear → derive from |Γin50|). When
  `__SrcZ` is absent the post-processor passes `reflDb = null` and Derive falls back to the legacy 50 Ω
  `IRL = 20·log10|Γin50|`. When `Zs = 50` the two agree exactly, so a genuinely-50 Ω source is unaffected.

### 3.4 `AMPM` — AM-to-PM conversion (deg)
The drive-up change in the DUT's transmission phase, per grid point, unwrapped (the reader's definition):
`AMPM[gi,pi] = trans_phase[gi, 0] − trans_phase[gi, pi]`, then `UnwrapDegInPlace`. The post-processor supplies
`trans_phase` from the spectra:

```
trans_phase(gi,pi) = ∠V[gi,pi, loadNode, 1] − ∠V[gi,pi, srcNode, 1]   (deg)   // through phase
```

AM/PM is a **relative** quantity (referenced to the lowest-drive point of each grid sweep), so the absolute
phase reference cancels — any consistent transmission-phase definition yields the same AM/PM curve.

### 3.5 Reuse, don't fork
The Zin/IRL/AMPM math lives **only** in `LoadpullDerivedFields.Derive`. The post-processor's job is to (a)
compute the *raw inputs* from the simulated spectra — `ginMag`/`ginPhaseDeg` (Γin for the Zin round-trip),
`transPhaseDeg` (for AM/PM), and `reflDb` (the source-referenced IRL of §3.3, computed from `Zin` + `__SrcZ`) —
then (b) call the shared helper — byte-identical to how `SplReader`/`LpcwaveReader` capture those inputs from
file columns and call the same helper. This guarantees simulated and measured derivations agree.

The one asymmetry: IRL's *reference impedance*. A simulated run knows the exact source impedance the tuner
presents (`__SrcZ`) and references IRL to it via `reflDb`; a measured `.spl`/`.lpcwave` either carries its own
return-loss column (used as-is) or, lacking one, falls back to the 50 Ω `|Γin|`. Both flow through the same
`reflDb → reflLin → |Γin|` priority in `Derive`.

### 3.6 Display-convention fixes (simulated runs only)
The engine reports two quantities in physics conventions that differ from what the Summary Table and
users expect; the post-processor corrects them **in place**, gated on `__SrcNodeIdx` (engine output only —
a measured `.spl`/`.lpcwave` already carries these in display form and has no such marker):

- **Idq sign:** the engine stores `BiasILoad`/`BiasISrc` with the passive sign (current *into* the device
  node → drain Idq negative). The post-processor negates them so Idq displays **positive**.
- **Efficiency units:** the engine emits `DE`/`PAE` as a 0..1 **fraction**; the post-processor multiplies by
  **100** so they display in **%** (matching the measured `.spl` `Eff[%]`/`PAE[%]` columns and the Summary
  Table header). The MXE search argmax is unaffected (monotonic scale).

These are the only in-place mutations; everything else is additive.

### 3.7 The `__Freq` carrier (engine provenance)
The LP FOM cubes carry no `freq` axis (single-frequency), so `LoadpullSurface` would report Freq = 0. The
**engine** emits a rank-1 `__Freq {freq}=[ToneHz]` carrier cube (same convention the `.spl` reader uses);
`LoadpullSurface.BuildFreqSlices` recovers the tone from it. This is engine provenance (like
`__SrcNodeIdx`), not a post-processor output — the post-processor doesn't know the tone frequency.

### 3.8 Summary-table metric registration (consumer requirement)
`LoadpullSurface` only loads cubes named in its `metricNames` whitelist into the per-grid drive-up store
that `Fit`/`MetricAtCoord` read. The derived metrics (`Pout_dBm`, `Zin_real`, `Zin_imag`, `AMPM`, `IRL`)
**must be in that whitelist** or the summary's `MetricAtCoord` returns NaN. The Summary Table's Power
column binds to **`Pout_dBm`** (not `Pout`, which is Watts) so its "Power (dBm)" header matches its values.
A two-tone run's `IM3L_dBc`, `IM3U_dBc`, `IM3L_dBm`, `IM3U_dBm` and `OIP3_dBm` are engine cubes the post-processor
passes through; they are in the whitelist too. Its spectra are on a `mixIndex` axis, so the `harmonic`-axis gate
below derives no Zin, IRL or AM-PM for it.

### 3.9 Presence-gating & idempotence
Additive outputs are added only if absent; the in-place fixes (§3.6) run once — a `__lpEnriched` sentinel
makes a repeat `Enrich` a full no-op (so the sign flip / ×100 are never applied twice). Inputs gate each
output (`__SrcNodeIdx` ≥ 0 + `V`/`INl` present → Zin/IRL/AMPM; `Pout` present → `Pout_dBm`). A DataSet with no
spectra (e.g. a measured `.spl` that already carries the derived fields) is returned unchanged — so the
post-processor is safe to run on any loadpull DataSet.

---

## 4. Group-awareness

A simulated LP `run.npy` nests its cubes under the analysis-name group (e.g. `LP1`); a flat `.spl` is at top
level (`group = ""`). `Enrich(ds, group)` reads and writes within the given group (group-qualified specs,
`ds["{group}.{name}"]`), mirroring `LoadpullSurface(ds, group)` (brief 09) and `LoadpullRecognition`
(brief 08). When the run pipeline enriches the engine's **flat** DataSet (before grouping), `group = ""`.

---

## 5. Where it runs

The **run pipeline** invokes the post-processor immediately after the engine, on the flat result, before the
results are grouped and written to `run.npy`:

```
SchematicRunService.RunNetlist:
    var ds = new LoadpullEngine(nl, tb).Run(p);
    ds = LoadpullPostProcessor.Enrich(ds);          // ← derived metrics added here
    // → RunResultsWriter groups ds under the analysis name → run.npy
```

So the persisted `run.npy` already carries the derived cubes, and the Data Display reads them with no
ingest-time work (and brief 08/09 recognition + group-aware surface pick them up automatically). The same
applies to the Loadpull-Pursuit follow-on `LoadpullData`.

**Engine stays pure:** `LoadpullEngine` gains only the two `__*NodeIdx` provenance cubes; it computes no
derived display metric.

---

## 6. Phase 2 — export to `.spl` / `.lpcwave`  (IMPLEMENTED)

The enriched `DataSet` is the single source for export. `SplWriter` and `LpcwaveWriter` (in
`RfCore.Loadpull`) consume it and emit the vendor column layout the readers parse, so a simulated run can be
saved as a measured-style file and re-opened (round-trip).

**As built:**
- **`LoadpullExportModel.Build(ds, group)`** flattens the canonical loadpull DataSet into one
  `LoadpullFreqBlock` per frequency (a leading `freq` axis ⇒ multi-frequency; otherwise the `__Freq` carrier
  supplies the single tone). The two writers share this model — which is *why* `.spl` ↔ `.lpcwave` is a free
  conversion: both formats read into, and write out of, the one canonical DataSet, so a DataSet parsed from
  either reader serializes to either writer (round-trip parity test `CrossFormat_SplToLpcwaveToSpl`).
- **Canonical column names.** Per the owner's decision, the writers emit the *simulation's own* canonical cube
  names as column headers (`Pout_dBm`, `Gt_dB`, `Efficiency`, `PAE`, `BiasILoad` (A), `Zin_real/imag`,
  `IRL_dB`, `AMPM_deg`, …) rather than deriving the exact HarmonicaRF/lpcwave spellings. The
  readers recognize them via **self-mapping `PassThrough` entries** added to `LoadpullFomDialect.Map` (e.g.
  `Efficiency → Efficiency`). Files therefore round-trip within circuitRF; they are not intended to feed
  external vendor tools (which expect `Eff_%`/`Iq_out_mA`). The pin/drive axis is written as `Psource[dBm]`
  (recognized by both readers); the source termination round-trips via `gamma_src1` (.spl) / `|GS@F0|`+
  `PhiS@F0[deg]` (.lpcwave).
- **Multi-frequency** is fully supported: `SplWriter` emits `Number of Frequencies = N` + per-freq
  `<fGHz> <nGrid> <nPin>` lines + one `Freq = X GHz` block each; `LpcwaveWriter` emits one
  `! Frequency = X GHz` block each. Read-back yields cubes over `{freq, gridPoint, pinStep}`.
- **UI:** two formats (`.spl`, `.lpcwave`) were added to `DataExporterViewModel`/`DataExporterDialog`. The
  format buttons appear **only** when the selected `run.npy` is loadpull-shaped (`LoadpullRecognition`); the
  INCLUDE panel becomes a single-select "LOADPULL ANALYSIS" group picker. `Zin_real/imag`/`IRL_dB`/`AMPM_deg`
  derived metrics (Phase 1) are exported when present.

Original design sketch (still accurate):

**Column mapping (`.spl`, HarmonicaRF layout — from `SplReader`):** per (grid point, drive step):
`Pavl[dBm]` (← `PavlDbm`), `Pout[dBm]` (← `Pout_dBm`), `Gt[dB]`/`Gp[dB]` (← `Gt`/`Gp`), `Eff[%]`/`PAE[%]`
(← `DE`/`PAE`×100), `Pdc[W]`, `gamma_ld` RI pair (← `GammaLoad`), `Gin` mag/phase (← Γin from `Zin`),
`trans_phase` (← from `AMPM` reconstruction or stored), bias columns (← `Bias*`). One block per frequency
(simulated runs are single-frequency today → one block); `ZSource` rank-1 `{freq}` from the source match.

**Resolved during implementation:** column spelling settled on canonical names + dialect self-mapping (above);
writer↔reader round-trip tests live in `LoadpullWriterTests` (single/multi-freq `.spl`+`.lpcwave`,
cross-format, and a real measured file); the Export action reuses the existing `DataExporterDialog`. The
post-processor (Phase 1) remains the prerequisite — the writer serializes its output, it does not re-derive.
**Still open:** a CLI export verb (the dialog covers the GUI path); optional emission of vendor-native column
spellings for external-tool interop.

---

## 7. Testing

- **Derived-field unit tests** (`LoadpullPostProcessor`): a synthetic engine-shaped DataSet (with `V`/`INl`,
  `__SrcNodeIdx`/`__LoadNodeIdx`, `Pout`) → `Enrich` adds `Pout_dBm`, `Zin_real`/`Zin_imag`, `IRL`, `AMPM`;
  values match hand-computed `LoadpullDerivedFields` output; idempotent re-run; no-op when inputs absent.
- **dBm correctness:** `Pout_dBm = 10log10(Pw)+30` (a known Pout → known dBm) — guards against a W↔dBm slip.
- **Zin from `Iin`, not `INl`** (`Enrich_PrefersIinOverINl_ForZinAndIrl`, RfCore): a DataSet whose
  `INl[src]` implies `Zin = 5000 Ω` but whose `Iin` implies `Zin = 80 Ω` → both `Zin_real` and the IRL are
  derived from `Iin`. Paired with the engine-side `LoadpullZinPassivesTests` (a 200 Ω gate shunt: `Iin =
  INl[gate] + V/Rg` to ~1e-12, `Zin = 192.3 Ω = 5000∥200`, canonical case `Iin == INl[gate]`).
- **IRL referenced to the source** (`Enrich_IRL_ReferencedToSourceImpedance_NotFixed50`, RfCore): with
  `__SrcZ` set to the conjugate match → `IRL < −100 dB` (near-perfect); with `__SrcZ = 50 Ω` → the legacy
  `−12.74 dB` (reference reduces out). `Zin_real` is unchanged (reference-free) across both.
- **End-to-end (run pipeline):** a small LP run → enrich → the Data Display contour metric list offers
  `Pout`/`Pout_dBm`/`Zin_real`/`Zin_imag`/`IRL`/`AMPM` (extends the metric-list regression test).
- **Phase 2 (done):** writer↔reader round-trip parity (`LoadpullWriterTests`, RfCore.Tests) — single- and
  multi-frequency `.spl`/`.lpcwave`, the `.spl`→`.lpcwave`→`.spl` cross-format hop, and a real measured file
  written to the other format and re-read; plus `DataExporterViewModelTests` T11–T14 (loadpull gating +
  `.spl`/`.lpcwave` export round-trip through the VM).

---

## 8. Non-goals / boundaries

- **No engine FOM migration.** `Gt`/`Gp`/`DE`/`PAE`/`Pdc` stay in the engine (they need the converged solve +
  bias the engine alone has). A future refactor *could* move all FOM math into the post-processor; not now.
- **No new on-disk format** for `run.npy` — derived cubes are ordinary `DataSet` cubes, exported by the
  existing `.npy` path. Firewall: `LoadpullPostProcessor` is headless RfCore (no Avalonia); only the run
  pipeline call site is in `src/Ui`.
- **Multi-frequency:** the post-processor and the Phase-2 writers carry a `freq` axis when one is present
  (frequency-swept LP stacks `freq` outermost) and write one block per frequency; a single-frequency run
  uses the `__Freq` carrier. Both writers and the readers handle `{freq, gridPoint, pinStep}` and the bare
  `{gridPoint, pinStep}` shapes.
