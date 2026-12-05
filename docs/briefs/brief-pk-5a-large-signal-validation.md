# Brief PK-5a — large-signal validation that answers PK-5's question

**Series:** PK (`brief-pk-0-overview.md`) · **Tag:** `R-pk5a-n` · **Depends on:** PK-4

## Why

PK-5 asks whether a model fitted to a kit's DC and multi-bias S-parameters predicts the kit's loadpull: output
power and PAE at compression, small-signal gain, S11 and S22. `model validate` could answer none of it directly. It
returned one RMS line per power sweep, simulated the device at the file's stated plane only, and biased it at the
stated gate voltage. Answering the question took a hand-written harmonic-balance bench. That bench also showed the
model drawing amperes at the top of the drain swing, which no requirement below anticipated (R-pk5a-0).

## Requirements

### R-pk5a-0 — A current continued past its data without a wall (added during the work)

Outside its training domain a table or ANN current is continued from the nearest edge with an added conductance that
grows with distance (the local law, MC-29). It is a wall that keeps Newton near the data, and a drain swing that
legitimately passes the last measured `vds` meets it as current the device does not draw. A third law, `Tangent`,
continues by value and slope only. It is chosen per document with `Steps.Current.Settings.Extrapolation`, written to
the `.cmodel` as `Extrapolation.Mode`, and honoured by the engine and the Verilog-A export. The default stays `Local`.

**Done.** `ExtrapolationMode.Tangent`, `GuidedExtrapolationTests.TheTangentLaw_ContinuesACurrentInAStraightLine`,
the format round trip in `CmodelFormatTests`.

### R-pk5a-1 — The compression comparison, on the verb

`model validate` (and `--json`, and the MCP `model` tool) reports, per power sweep: the compression point used (P3dB
when the measured sweep reaches 3 dB below its peak gain, otherwise P1dB, and which), measured and modelled Pout at
it, PAE at it, the small-signal gain, and each difference beside its tolerance.

**Done**, with the existing `PowerDb` and `EfficiencyPoints` tolerances; the numbers are the item's `values` in `--json`.
`PowerSweepCompression`, `ValidationServiceTests.PowerSweepCompression_IsReferencedToThePeakGain`. **Open:** the
per-drive Pout, Gain, PAE, Id and Ig in `--json` (they are in the item's DataSet and in `model report`).

### R-pk5a-2 — A fixture between the stated terminations and the device

A `LargeSignal` set at the `probe` (or `instrument`) plane is simulated behind the document's `TwoPorts` pads, the
output read at the load. **Done** for power sweeps; `ValidationServiceTests.PowerSweep_AtTheProbePlane_…`. Pads now
stale no fit unless a set the fits read is measured before them (`CmcStamps.ReadsPads`). **Open:** `Network` and
`OpenShort` pads, two-tone sweeps and loadpull files (each says the pads were not used).

### R-pk5a-3 — Bias by quiescent current

`LargeSignal.IdQuiescent` (amps): validation biases the model at the gate voltage that draws it at the stated `Vds`
and reports that voltage beside the stated one. **Done** for power sweeps, same test. **Open:** two-tone and loadpull.

### R-pk5a-4 — One input power

Gain is `Pout − Pin` with the file's `Pin`; PAE uses the same `Pin`, as the file's own PAE column does. **Done.**

### R-pk5a-5 — A dispersion-fitted model under drive (deferred)

A model fitted with `Dispersion` compressed about 20 dB early in harmonic balance. **Cause found:** the wall of
R-pk5a-0 in `IdRF`. The slow term follows the cycle average of `IdDC − IdRF`, so a wall in `IdRF` shifts the whole
waveform by hundreds of milliamps. Under `Tangent` the average current is right. **Open:**
- A few drives fail to converge with `Tau` 1 µs at a tone of tens of GHz.
- The `IdRF` fit's own accuracy at the operating bias: its S21 error there was no smaller than without dispersion.
- Under drive at the knee it draws negative current.

Each needs one test on invented data before it is called fixed. **Deferred by the owner.** Rerun through the verb with
the tangent law, the probe-plane pads and the quiescent bias, the dispersion model still never reaches P3dB, and its
small-signal gain is 1.3–1.7 dB low. The formulation is the one MC-7 specifies, so a fix belongs to the fit, not to the
equation.

### R-pk5a-6 — A copied `.cmc`

Confirmed: the cache is `<name>.cmc-cache` beside the document, so a copy has none (it never shared the original's).
The export's refusal now names the folder and both remedies. **Done**,
`ModelComposerExportStepTests.AFitWhoseArraysAreMissing_IsRefusedNamingTheCacheFolder`.

### R-pk5a-7 — S validated where a kit validates it (new)

A kit's model handbook compares S at a handful of operating biases, not over the whole measured grid, and a fit is
judged there. `model validate` gives one |ΔS| median and 95th percentile over every bias and frequency. Add a bias and
frequency selection to the S item (stated in the `.cmc`'s validation settings), and report S11/S22 as the complex VSWR
between model and measurement beside |ΔS|, per the repository's benchmarking rule. **Done**: `Steps.Validate.Settings`
`SBiases` (each matched to a data bias within 1 mV, else refused naming the nearest), `SBand`, and `Tolerances.SVswr`.
Without that tolerance the VSWR is reported and not graded, because over a whole grid a near-open reflection makes the
largest VSWR unbounded. The verb's six-bias VSWR matched an independent script to three figures.
`ValidationServiceTests.SParams_AtStatedBiasesAndBand_ReportTheReflectionsAsAVswr`.

## The P3dB gate

Output power at compression is held to ±0.25 dB of the measurement. A larger miss is accepted for a device only where
the kit's own published model misses the same measurement by as much, compared in the same way. A fit cannot be asked
to reproduce what the kit's data does not hold. The comparison and its numbers stay in the owner's private notes.

## Gates

Each requirement's test on invented data. PK-5's comparison repeated through the verb alone, in the owner's private
notes, matching the hand-built bench's numbers. **Met** for power sweeps, to the hundredth of a dB.
