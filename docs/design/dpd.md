# Digital predistortion (DPD) — design and adapter note

Status: PROPOSED (Gate 0). Branch `dpd-dev` off upstream `430bc2f89` (1.10.10). Nothing here is built yet.

## 1. What it is

A DPD analysis for any amplifier bench that already has an Envelope analysis and a `MOD_Source`. The user
picks a DPD reference plane A and an observation plane B. The circuit between them is a black box. The DPD
analysis runs the envelope without DPD, identifies a behavioural inverse, drives the bench again with the
predistorted record u(n), iterates, and reports the before/after PSD, ACLR, EVM, NMSE, AM-AM, AM-PM, CCDF, Pout,
gain, DE and PAE at matched average output power.

It reuses what exists: the Signal Designer makes x(n), the envelope engine is the measurement, `SignalMeasure`
does the PSD and ACLR, and `SignalEvm` does the EVM. The new code is the DSP (basis, identification, alignment,
models) and the loop.

## 2. Where each piece sits (follows the `tran` analysis as the newest template)

| Layer | New code | Reuses |
|---|---|---|
| RfCore (pure DSP, no engine, no UI) | `src/RfCore/Dpd/`: `DpdBasis` (MP, GMP, …), `DpdIdentify` (LS / ridge via NumFlat QR/SVD; RLS/LMS later), `DpdAlign` (integer + fractional delay, complex gain), `DpdMetrics` (NMSE vs x, matched-power helpers), `DpdModels` (registry, `params` schema, citation, n_coeffs, FLOPs, JSON save/load) | NumFlat `Mat<Complex>`, `SignalMeasure` (Welch PSD, ACLR, PAPR, CCDF), `SignalEvm.Demodulate/Evaluate`, `IqFile` |
| Core | `DpdAnalysis` in `Analysis.cs`; `dpd` row in `AnalysisDirectiveSchema`; `CnlReader` / `CnlWriter`; `TimeDomainUse` | the env directive grammar |
| Engine | `src/Engine/Dpd/DpdRunner.cs`: the loop. Calls `EnvelopeRunner.Resolve` + `EnvelopeRunner.Record` (in process; gives `Drive`, labeled-net `Probe`, `IProbeVoltage/Current`, `Time`, settle skip). Writes the `DPD1.*` cubes. | `EnvelopeRunner`, `ParametricSweepEngine` (DPD inside a Pin sweep later) |
| Design | `AnalysisSerialization` (`.csch` DTO), `CircuitEvaluation` dispatch (`DescribePlanned`, `RunTypedAnalysis`) | |
| CLI | `circuitrf dpd <bench.csch> [-a DPD1] [-o out.npy]` in `src/Cli/Dpd.cs`; `CliEntry` dispatch, `ToolCatalog`, `Explain`, `Check` | the GUI's own runner (R-aut3-1: the verb owns no logic) |
| UI | DPD card: `DpdBodyViewModel` + `DpdBodyView.axaml` in the analysis editor dialog (same as `EnvBodyView`), card row badge "DPD", list name, duplicate | CommunityToolkit MVVM, `Border.card/pane`, `CrfTileBorderBrush`, Data Display `PlotControl`, light/dark sync |
| Example | `examples/DPD/` copied from `examples/Envelope` (same 48 V GaN PA, same FET sub-cell), bench `DPD_NR20` with the env card + DPD card, `DPD_NR20.cdd`, README; `examples/DPD Two Carriers/` (DPD_2C400), `examples.json` row in "Nonlinear" | |
| Docs | this note, `docs/briefs/brief-dpd-<n>-*.md` per phase, `docs/user/src/reference/simulations.md` cube list, `RESOLVED.md` findings | |
| Tests | `tests/RfCore.Tests/Dpd/*` (DSP acceptance on a synthetic PA), `tests/Engine.Tests/Dpd/*` (loop on a small circuit), `NetlistContractTests`, `AnalysisClonePropertyParityTests`, CLI catalog/ids, example gates | xUnit |

## 3. Adapter facts (from the upstream code)

**x(n), the stimulus.** `MOD_Source` (`ModSourceModel.cs:140-186`): `Carrier[i]` strings, `Pavg`, `Fc`, `Z`, `Record`,
`Clip`, `Shaping`. The record is cached by `SignalCache` (`SignalSpec.CacheKey`). `VsPeak = sqrt(8·Re Z·Pavg)` is
the peak drive of a unit-mean-power composite. For NR/LTE the ideal symbols are regenerated from the seed
(`OfdmGenerator.IdealSymbols`), so EVM against the original x is available.

**Injection of u(n).** A `FILE` carrier (`FILE;File=…;Fs=…`) reads `I Q` text and normalises it to unit mean
power. The runner therefore:
- writes each iteration's u(n) under a new name (the cache keys on length + mtime);
- adds a `# channel_bw_hz` header so the step and band edges stay those of the original signal;
- sets `Pavg_u = Pavg_x + 10·log10(mean|u|² / mean|x|²)`;
- forces `Clip` off on the DPD source.

The native Fs of u(n) must hold the expanded bandwidth: NR 20 is generated at 122.88 MS/s, which holds 5 × 20 MHz.
An in-memory hook (a `SignalCache` registration) would avoid the files. That is the alternative in Gate 0 Q2.

**Planes A and B.**
- **Case 1, A = source plane.** `Drive[row][step]` from `EnvelopeRunner.Record` is the available-drive phasor.
- **Case 2, A = interior.** A labeled net (`Probe`) or an IProbe voltage. Before the loop, a low-drive run
  identifies a complex FIR source→A compensator.
- **B** is a labeled net voltage, or an IProbe (V, I, or power wave a/b at Z0, from `IProbeVoltage/Current`).
- All are peak phasors at harmonic 1.

**Time grid.** The envelope step is `1/(DPD rate × Accuracy)` when that rate is at least 4 × the signal's span (a stated Step is used as written); otherwise, and on the lattice, `1/(signal rate × Accuracy)`. With Segments auto and a stated Warmup, a single envelope is cut into one segment per core,
none shorter than the warm-up (or 5 µs). The runner resamples B back
to the record rate (`Fft.ResamplePeriodic`). It trims to `__EnvMeasureFrom_s` and keeps a whole number of records.
`Stop` must be a multiple of the record length so the record does not wrap mid-run.

**Metrics.**
- PSD and ACLR are computed with `SignalMeasure` using the ORIGINAL carrier's band definitions (NR: N_RB·12·SCS), so
  the no-DPD figures equal the envelope's own `ENV1.ACLR` (acceptance test 4). A FILE carrier's own ACLR uses 0.9·BW,
  so it is not used.
- EVM: `SignalEvm.Demodulate` + `Evaluate` on the B record against the original NR record. A FILE carrier gets no EVM
  from the envelope.
- The built-in envelope NMSE measures the PA against its own drive, with integer lag only. The DPD NMSE is B/G
  against the original x, with fractional delay, computed in `DpdMetrics`.
- PAE uses the bench's supply IProbe (`IDC`) and `Pin_del`, as in the Envelope example's `MeasPA`.

**Limits taken as given.**
- Single envelope only (one fundamental group). The lattice has no AM-AM and splits the drive per tone group, so
  multi-band DPD (Phase 5) needs its own design.
- The iteration count cannot be a sweep axis: the loop lives in `DpdRunner`.
- The upstream engine is used as is. The local engine fixes are not part of this work.

## 4. Proposed DPD card / directive

```
analysis type=dpd name=DPD1 Envelope=ENV1 Source=SRC1 A=source B=Iout Quantity=V
  Model=GMP Ka=5 La=4 Kb=3 Lb=2 Mb=2 Kc=3 Lc=2 Mc=2 OddOnly=no
  Learning=ILA Solver=ridge Lambda=auto Iterations=5 Stop_dNMSE=0.2 Train=0.5
  Drive=Compression Comp=4 dB   (or Drive=Pout Pout=40 dBm, or Drive=Pin Pin=10 dBm)  Gain=target_pout
  Cfr=8 dB  CorrectionBW=100 MHz  RefBandLimit=yes
```

Drive level (decision D10). `Drive=Pin` runs at the given available input power. `Drive=Pout` is approximate by
design, with no matching loop: one probe envelope run at a guessed Pin gives the instantaneous AM-AM / AM-PM of the
plant; the input record is scaled through that curve to find the Pin whose predicted average output equals the target,
and the real run goes ahead at that Pin. After DPD the linearised gain G sets the DPD state's drive the same way, in
one step. The report gives target and actual Pout side by side (typically within a few tenths of a dB; memory and
bias-network effects are what the one-shot estimate leaves out).

Cubes `DPD1.*` (each with a `state` axis {no DPD, DPD}, plus an iteration axis where it applies):
- `PSD` for x, u, y0, yDPD
- `ACLR` (Pch, ACPR1L/U, ACPR2L/U), `EVM` (rms/peak/MER), `NMSE_dB` (identification and validation)
- `AMAM`, `AMPM`, `CCDF`, `PAPR_dB`, `Pavg_dBm`, `Gt_dB`, `DE_pct`, `PAE_pct`
- `Iter` log (NMSE, ACPR, EVM, Pout, cond Φ, ‖c‖), `Coeffs`
- the u(n) record path

## 5. Phases

As in the build prompt, with Phase 1 = the RfCore DSP + its synthetic-PA tests (acceptance 1, 2, 3, 5, 6, 11), no
circuit yet. Phase 2 = the card, runner, CLI verb, `examples/DPD` and the before/after report on the GaN PA.

## 6. Reference signal, CFR and correction bandwidth (decisions D12-D14)

- Reference x (D12): the Signal Designer carrier with a raised-cosine band limit (NR20: flat to 9.25 MHz, zero from
  10.75 MHz). Removes the -80 dBc shaping shelf and the step at the native band edge; the Signal Designer is unchanged.
- CFR (D13): `Cfr=<PAPR dB>` reuses the Signal Designer's peak-cancellation clip on x before the DPD; its EVM cost is
  reported against the ideal symbols. The compression-point drive can back off by the original or the CFR PAPR.
- Correction bandwidth (D14): band-limited DPD. The predistorted u, the observed y and every basis column are filtered to
  `CorrectionBW` (raised-cosine edge, 10 % of the half-width); the ILC error likewise. For a 20 MHz carrier, 60 MHz
  corrects the channel and ACPR1 L/U, 100 MHz also ACPR2. Outside the band the PA output is left as it is. The DPD rate
  must exceed the correction bandwidth (122.88 MS/s holds 100 MHz).

## 7. Phase 2 as built (circuit in the loop)

- **Directive.** `analysis <name> type=dpd Key=value ...`; the keys and defaults are `DpdAnalysis.Keys` (one table feeds the schema,
  `explain`, the card and the writer, which writes only keys that differ from their defaults). The `.csch` stores the same set (`Dpd`).
- **Run.** `DpdRunner.Run` takes the bench's envelope analysis (`Envelope=`) as the measurement. Each call puts the predistorted
  signal into the MOD_Source with `ModSourceModel.UseSignal` (in memory; D7 revised: a FILE carrier would leak into the signal caches),
  runs `EnvelopeRunner.Record` for one signal record after the warm-up, and reads node B (IProbe V and I, or a net voltage).
  Refusals are coded diagnostics (`dpd.*`, `DpdDiagnostics`).
- **Result.** Group `<name>`: PSD, PSD_ref, ACLR, EVM_pct, Pin_dBm, Pavg_dBm, Gt_dB, DE_pct, NMSE_dB, PAPR_dB, AMAM, AMPM, CCDF,
  NMSE_iter, ACPR1_iter, Pout_iter, Coeffs, with a `state` axis (no DPD, DPD) where it applies.
- **Before the first long run.** The CW sweep says what the amplifier can give: `Drive=Pout` with peaks above it holds them there. Up to 0.1 dB short runs and
  says so (`dpd.drive.peaks-held`, cube `__DpdPeakShort_dB`); more asks through `RunControl.Confirm`, *Run Anyway* or *Cancel*, and with nobody to ask is refused
  (`dpd.drive.peaks-above-saturation`), naming the Cfr that fits and `--force`. One function, `DpdPeaks.Short`. Then the 8 highest peaks of the signal are run alone, ±0.2 µs each after 0.5 µs of warm-up, with the DPD the sweep predicts; one that does not converge is a
  refusal (`dpd.trial.not-converged`). A lattice and a record under 0.1 ms have no trial.
- **`PeakLimit`.** The most input power the DPD may play, `auto` = 1 dB over the input at which the sweep reaches the signal's peak output, or dBm, or `off`. Samples held at it
  are counted in a note.
- **`Baseband`.** IProbes in series with a device's pads, first node at the circuit, separated by commas; a `+` joins one device's several pads (mean voltage, summed
  current). The result has `Zbb [state, probe, freq]`: the voltage over the current out of the device, from the envelope at DC, averaged to about 0.25 MHz. NaN where the
  current is 60 dB under its strongest or explains less than 0.9 of the voltage. No further run. Not for carriers in two tone groups.
- **CLI.** `circuitrf dpd <bench> [-a name] [--key Key=value]... [--set v=e]... [-o out]`. Notes come as they happen, and every 30 s the share done and the time left.
- **GUI.** DPD in Add Analysis; the card follows the Envelope card (signal path, drive, model, learning, signal conditioning; More).
- **Example.** `examples/DPD` (DPD_NR20): ACPR1 -25.5 -> -85.2 dBc, EVM 10.4 -> 2.2 % (the CFR floor), 5 envelope runs, 4.7 min on one node.

## 8. Phase 3 as built (model library, pruning, learning, solvers, sweep)

- **Models.** `Model=Volterra` (baseband Volterra, odd orders up to K, lags 0..M-1, one column per distinct product
  Π x(n-l) Π x*(n-m); Eun & Powers 1997) and `Model=DDR` with `R=` (Volterra terms with at most R factors of non-zero lag;
  Zhu, Pedro & Brazil 2006, doi:10.1109/TMTT.2006.883243). `Model=MVolterra` and
  `Model=MDDR` (user 2026-12-15) add the even orders up to K the published series leave out: each odd product of order 2p+1 times one
  |x(n-d)|, d = 0..M-1, which counts as one factor for the order and, when d > 0, for R (even orders: Ding & Zhou 2004,
  doi:10.1109/TVT.2003.822001). Volterra and DDR stay as published. `DpdTerm` carries the product lags; `DpdModelSpec.Keep` restricts any
  model to a subset of its terms. A model of more than 600 terms is refused before any circuit run (`dpd.model.too-large`).
- **Pruning.** `Prune=omp|lasso`, `PruneTerms=`: before the first iteration the full post-inverse basis (y0/G -> x) is reduced
  (`DpdSolve.Omp`: greedy, re-orthogonalised residual; `DpdSolve.Lasso`: coordinate descent on the Gram matrix, alpha by bisection).
  The linear term is always kept.
- **Learning.** `Learning=DLA` (`DpdDla`): damped Gauss-Newton on the true error; each iteration fits a memoryless forward model
  to (u, y/G), takes its Wirtinger derivatives A, B and solves e ≈ AΦΔc + B conj(ΦΔc) with Re/Im Δc as real unknowns
  (Zhou & DeBrunner 2007, doi:10.1109/TSP.2006.882058). `Learning=ILC` with `IlcFit=yes` (default) fits the model to x -> u_opt
  and runs it as the DPD state; the ILC input stays as the bound (`PSD_bound`, `__DpdIlcBound*`).
- **Solvers.** `Solver=rls` (forgetting `Forgetting=`), `Solver=lms` (normalised, `LmsStep=`, `Epochs=`), both on the unit-norm columns.
- **Sweep.** `Sweep=models` with `SweepModels`, `SweepK`, `SweepM`: every candidate is fitted offline as post-inverse on the DPD state's
  run and scored on the validation half (`DpdSweep`); the OMP path of the largest GMP adds pruned candidates; `Verify=N` learns the best N
  Pareto candidates again in the loop. Result cube `Sweep [candidate, metric]` (Coeffs, Flops, NMSE_val_dB, NMSE_train_dB, Pareto,
  ACPR1_dBc, EVM_pct, NMSE_loop_dB); scalars `__DpdCoeffs`, `__DpdFlops`.
- **Not in Phase 3.** Orthogonal MP, LUT, Hammerstein / Wiener, EMP (Tier-1 table) are not built.

## 9. Phase 4 as built (impairments, IQ-imbalance-aware DPD)

- **Blocks** (`RfCore/Dpd/DpdImpairments.cs`, all off by default). TX, on u before the PA: DAC bits + full-scale clip, ZOH droop,
  reconstruction filter (Butterworth), I/Q skew + gain / phase imbalance (y = mu u + nu u*), LO leakage, LO phase noise (dBc/Hz profile)
  and CFO, baseband filter. ORx, on what the identification sees: BW, IQ imbalance, DC, own phase noise, AWGN, ADC bits, gain error.
  Metrics (PSD, ACLR, EVM, NMSE) always use the true PA output.
- **Shared LO** (`LoShared=yes`, default): the ORx takes the TX LO rotation (phase noise + CFO) off the observation, as a transmitter whose
  observation receiver uses the TX LO does; the PA output keeps it. EVM is measured with the known CFO removed (carrier tracking).
- **IQ-aware DPD.** `ConjK`/`ConjM`: conjugate block x*(n-l)|x(n-l)|^k in any model (Anttila, Handel & Valkama, IEEE T-MTT 58, 2010,
  doi:10.1109/TMTT.2010.2041579). `IqCorrector=yes`: a widely linear FIR corrector (`DpdIqCorrector`, `IqTaps`) fitted once on the no-DPD
  run and placed between the DPD and the modulator (frequency-domain 2x2 inverse per bin pair f, -f).
- **Results.** `Image_dBc [state, carrier]` for off-centre carriers; `__DpdIqCorrectorIrr_dB`.
- **Sensitivity table.** One server job per impairment (`runs/phase4/launch.sh`), reported against the ideal run; the synthetic table is
  test SEN.
- **Not built.** ORx undersampling (ADC rate below the DPD rate).

## 10. Case 2 as built (DPD plane at an interior node)

- `NodeA=<IProbe or labeled net>` (blank = the source, Case 1). Before the drive is set, a low-drive run (`NodeAProbe`, dB re the
  MOD_Source Pavg) gives the source drive s and node A's voltage; `DpdPathCompensator` fits the source -> A FIR (`NodeATaps`, centred lags)
  and drives the source with its regularised inverse C(f) = H(0) conj H / (|H|^2 + lambda |H(0)|^2), so node A sees H(0) u. The drive
  probes and every learning run go through it; identification is u (seen at A) -> y at B.
- `NodeAComp=mp`: a memory polynomial in front of the FIR inverse, fitted at the operating drive on what the FIR leaves (centred window).
- Every run logs the residual of v_A against u (`NodeA_residual_dB [iteration]`); a note warns above -30 dB. `NodeA_H` holds the FIR;
  `Pin_dBm` is the source power actually played. Refusal `dpd.node-a.not-found`.
- Tests: AT8 (dispersive network: -27.3 dB uncompensated, -84.0 dB compensated; DPD at A = DPD at the PA input), AT8b (MP option).

## 11. Phase 5 as built (multi-band, neural networks, DVR)

- **Scope.** Dual-input / MIMO DPD is not built (user decision). Multi-band runs on one wide envelope: every band lies inside the DPD
  sample rate; bands GHz apart (lattice envelope) are out of scope.
- **Multi-band** (`RfCore/Dpd/DpdMultiBand.cs`, `MultiBand=yes`, 2 to 4 carriers of the MOD_Source). Each band is split out by
  down-conversion and a smooth band limit to half way to its neighbour; band i's predistorter is
  u_i = sum c x_i(n-m) prod_o |x_o(n-m)|^a_o (Bassam, Helaoui & Ghannouchi 2-D DPD, extended to N bands), learned by ILA per band.
  `SubBand=yes` adds the IM3 sub-band terms x1^2 x2* |x1|^2a |x2|^2b at 2f1-f2 / 2f2-f1, learned on the true error (`SubBandK`).
  Cube `IM_dBc [state, product]` (IM3L, IM3U, IM5L, IM5U) for two carriers.
- **Three and four bands.** Two additions make the N-band model hold with more than two carriers:
  - *Equal windows* (`DpdBands.AutoHalfWidths`): every automatic window takes the narrowest band's half-width. A wider window on one band
    takes in an uncorrected product (f1 - f2 + f3 sits as far from f3 as f1 from f2), which then disturbs |x_o| in every band's terms.
  - *In-band mixing terms* (`BandMix`, auto = K with 3 or 4 bands, off with 2; own extension): products prod x_o^v_o with sum v = 1 whose
    spectrum reaches the band's adjacent channel, at their own offset from the band centre, times envelope powers up to the total order K.
    Only those products are added (3 carriers K7: 12 per lag; 4 carriers K7: 35-49). With them the fit's columns are band-limited to the
    window like the target. Tests `MIX_*`.
- **Drive with widely spaced carriers.** The compression probe's AM-AM is read against the probe input filtered by the PA's own linear
  FIR (17 taps, fitted on the samples below half the RMS); with carriers +-40 MHz apart the raw instantaneous AM-AM's low bins see the
  uncancelled dispersion and P4dB was read tens of dB low. A PA without linear memory gives the same curve as before (test CMP).
- **Neural networks** (`RfCore/Dpd/DpdNeural.cs`, `Model=RVTDNN|ARVTDNN|R2TDNN`): real-valued time-delay networks, M taps of I/Q
  (ARVTDNN adds |x|, |x|^2, |x|^3; R2TDNN adds an identity shortcut), tanh layers `NnHidden`, Adam with cosine learning-rate decay to
  1 %, `NnEpochs`, `NnRate`, `NnSeed`. Deterministic (fixed batch slices summed in a fixed order). Used as the ILA post-inverse, or fitted
  to the ILC input (`Learning=ILC`). Scalars `__DpdCoeffs` (parameters), `__DpdFlops`.
- **DVR** (`Model=DVR`, Zhu, IEEE T-MTT 63(2), 2015): y = sum_i a_i x(n-i) + sum_k sum_i c_ki,1 ||x(n-i)| - b_k| e^{j theta(n-i)}
  + sum_k sum_i c_ki,21 ||x(n-i)| - b_k| e^{j theta(n-i)} |x(n)|; K zones (`K`), M taps; thresholds at zone mid-points
  b_k = (k - 1/2)/K x the input peak (b = 0 would repeat the linear taps; thresholds above a compressed record give collinear columns).
  M + 2KM terms. The magnitude-selective (MSA) zone selection is not built.
- **Band-limited Volterra** is the correction bandwidth of section 6 (D14): u, the observation and the basis columns are tapered to
  `CorrectionBW`; no separate model.
- Refusal `dpd.multiband.carriers`. Tests: NB, AT10a (2-D + sub-band), NN, DVR, CMP.


## 12. Wide-IBW multi-band on the lattice plant (Phase 5b)

- **Plant** (`Plant=auto|single|lattice`). `lattice` runs the PA on the two-fundamental lattice envelope: each carrier group is
  played as one File carrier at its offset (the drive's window, at the band rate), and the output is rebuilt at the DPD rate as the
  sum of every fundamental-zone lattice product shifted to its offset from Fc. The lattice keeps one of each conjugate pair, so a
  product stored with k1 + k2 = −1 (e.g. (1,−2) at f1 − 2f2 < 0) is the zone's (−1,2) product read conjugated at −f. Drive outside
  the two windows cannot be played (noted once per run); sub-band corrections and a Case 2 node A are refused
  (`dpd.plant.lattice-unsupported`), fewer than two groups too (`dpd.plant.lattice-groups`). `auto` = single, the faster plant, unless
  MultiBand without SubBand has two groups whose record as one envelope passes 4 million steps (about 6 GB) or whose third-order products
  reach DC. Two groups take the lattice's `Rate=auto` on either plant. `MixOrder` caps the mixing order (env = the envelope analysis's own).
- **Bands** (`Bands=auto` or `centre:half-width, ...` in Hz). Auto: one per carrier (group), half-width `BandWindow` = 7 carrier
  bandwidths, at most half the distance to the next band. The correction fades over the outer `BandTaper` = 30 % of the window, so the
  corrected skirt meets the PA's own regrowth without a step (3 BW without a fade left a 16 dB hump at ±60 MHz; 7 BW: 0.5 dB).
- **Band rate** (`BandRate=auto|full|Hz`): each band's baseband is decimated to the smallest 1.92 MHz·2^k rate holding its window
  (491.52 MS/s for NR20 at 7 BW), so its M taps count there; the composite stays at the DPD rate. `Rate=auto` on the lattice: the
  smallest such rate holding both IM3 bands with their windows (1966.08 MS/s at 400 MHz IBW, 3932.16 MS/s at 600 and 800).
- **ACPR meter.** The Welch segment grows with the rate (`DpdMetrics.SpectrumLength`, bins of 30 kHz or less). A fixed 8192 points gave
  480 kHz bins at 3932 MS/s, whose window skirt read a clean carrier at −65.7 dBc (−79.1 at 1966 MS/s); it now reads −124 at every rate.
- **Compression point.** `DpdCompression.Find` takes the crossing nearest the top of the AM-AM curve: widely spaced carriers scatter the
  low bins, and a scattered bin was once read as P4dB.
- **In-band iteration rule**: multi-band iterations (best, rollback, stop) are judged on the error inside the bands (+ the IM3
  bands with SubBand), not on the whole composite, whose IM3 the band DPDs cannot reach.
- `PerBandAlign` (option, off): each band its own delay and gain; no gain seen on the GaN PA.
- Check (GaN PA, 2 x NR20): lattice vs single envelope at 400 MHz IBW, same probe: P4dB 39.44 vs 39.53 dBm, no-DPD ACPR1
  −26.6 vs −26.9 dBc; 53.5 min single (7.86 GS/s) vs 8.2 min lattice for the same three PA runs. At ±40 MHz: P4dB 39.42 vs
  39.44 dBm, no-DPD ACPR1 −26.9 in both. These times are from before the envelope's own device pass (`src/Engine/RESOLVED.md`,
  2026-12-29): the single envelope has it and the lattice has not, so a circuit with many nonlinear nodes now runs many times faster
  with `Plant=single`.
- Results: GaN PA, 2 x NR20, K13 M2, 7 BW window, worst ACPR1 (no DPD −26.5): dual-band −79.4 / −79.5 / −79.1 dBc at 400 / 600 / 800 MHz
  IBW (M4 within 0.3 dB, so the DPD_2C400 example uses M = 2); one wide MP K9 M4 over its full bandwidth (`Plant=single`)
  −59.7 / −61.0 / −52.5. On the lattice plant the same wide DPD reads −48.6 / −48.5 / −45.1, because its drive outside the two bands
  is not played: compare a wide DPD on the single plant only. Two-band IM3 stays near −24 dBc with the dual-band DPD (no SubBand).
  At 100 MHz IBW the two are equal (dual-band K13 M4 −60.0, one wide −61.0).
- **Alignment.** Two narrow carriers far apart give a correlation with many nearly equal peaks; `DpdAlign` compares every peak within
  10 % of the highest at its fractional maximum. Before, 600 and 800 MHz runs locked several samples off (test `ALN_*`).
- **Three and four bands** (single plant, NR20 carriers, K9 M2 with equal windows and mixing terms; one wide MP K9 M4 in brackets), worst ACPR1:
  3 carriers over 320 MHz −63.3 (−64.2) dBc, 3 over 520 MHz −68.4 (−64.9), 4 over 800 MHz −60.4 (−61.5). Without both additions: −38.3, −39.7, −40.1;
  equal windows alone: −39.3 (3 carriers, 320 MHz). The price is size: 1772 to 5996 coefficients against 36. K11 adds nothing (−63.6 at 320 MHz).
- Tests: `WB400_DualBand_BeatsOneWideDpd_BandRateAsGood` (W-H PA with ~10 ns memory: 1-D MP K7 M4 −64.6, dual-band −85.6 dBc,
  same at 122.88 and 1966 MS/s per band). `MET_CleanSignalAcpr_IsNotTheMeter`.

## 12b. Time points per RF cycle

- The envelope engine evaluates the device equations on `FftOverSample x nextpow2(4 MaxHarm)` points per RF cycle: 16 for MaxHarm 3, 32
  for 5. A device that turns on sharply inside the cycle (Doherty peaking) aliases on 16 points, and the fundamental then depends on
  16 x the carrier phase. That error is not a function of the baseband input, so every DPD model stops on it.
- `RfPoints=auto|32|16` (any power of two from 16): auto = 64, on every single-envelope PA run and on the CW drive sweep. The envelope
  analysis run by itself is unchanged. A value under the engine's smallest grid gives that grid (said in the notes). The lattice has its
  own sampling. Refusal `dpd.plant.rf-points`.
- On a Doherty, a 16-point grid held every model about 15 dB short of the correction reached on 64 points; 128 points gave
  the same as 64. More points cost run time (about x1.4 to x2 from 16 to 64).

## 13. Parametric sweeps around a DPD

- A `parametric_sweep` takes a dpd analysis as its inner one (`ParametricSweepEngine` -> `DpdRunner`), one full learning run per value, one
  after another. The sweep variable reaches the circuit as ever, and also the directive: every numeric key may be an expression of the
  bench's variables (`K=order`, `Pout=Pset+1`, `DpdAnalysis.Expressions`, resolved by `DpdRunner.Resolve`; refusal `dpd.value.bad`).
  Word keys (Model, Learning, Drive, ...) are not expressions.
- Points come back on different axes (drive, rate, iterations, terms), so `DpdStack.Align` puts them on one before stacking: `freq` and
  `Pin_inst` interpolated onto a common grid, index axes padded with NaN, a cube some points lack NaN there. Each `__DpdX` scalar is also
  given as the swept cube `DpdX`. A refused point is NaN with a warning naming its value; the others are kept.
- `circuitrf dpd` runs the sweep when one wraps the dpd, as `hb` and `tran` do. Example `DPD_Sweep`. Tests: `DpdSweepTests` (Engine).

## 14. Finding the drive (decision D29)

- `Drive=pout` and `Drive=compression` need the PA's AM-AM. `DriveBy=cw` (default) takes it from a harmonic-balance power sweep at Fc
  (`DpdCwSweep`): the MOD_Source is a CW tone of its Pavg in HB, 1 dB steps from Pavg - 25 dB, warm-started, up to the target's peaks
  (pout) or 1 dB past `Comp` (compression). The signal through that static curve goes to the same `DpdDrive.ScaleForPout` /
  `DpdCompression.Find` the probe run fed, so the rules of D10 and D11 are unchanged.
- The curve has no memory. The no-DPD run, needed anyway, is the check: within `PoutTol` (0.5 dB) it is kept as the first learning run;
  otherwise the drive is rescaled from its own AM-AM and it is repeated once. Never a loop.
- `KnownGain` (Drive=pout) skips the sweep: Pin = Pout - KnownGain, with the same check. Each run prints the value to use.
- `DriveBy=signal` is the former probe run (`Probe`). It is also the fallback: the sweep not converging or not reaching the drive, and
  always used for Case 2 (NodeA), where the source drive goes through the compensator. With `IqCorrector=yes` the check is skipped.
- Cost: about 0.2 s on the example PA, against minutes for one full envelope run.
