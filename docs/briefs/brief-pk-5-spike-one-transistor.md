# Brief PK-5 — spike: one transistor fitted to a foundry's measurements (go/no-go)

**Series:** PK (`brief-pk-0-overview.md`) · **Tag:** `R-pk5-n` · **Depends on:** PK-4

## Why

Everything in D4 rests on one assumption that has not been tested: that Model Composer, fed only the
DC-IV and multi-bias S-parameters a foundry ships, produces a model of a short-gate power pHEMT that
predicts large-signal behaviour within the owner's tolerances. If it does not, the transistor half of
the series needs a different approach, and that is cheaper to learn now than after PK-6.

## Scope

**One size of one FET family**, the one with the most complete data: DC-IV at more than one
temperature, multi-bias S-parameters, and loadpull at the same bias. Everything process-specific is done
**outside the repository**, and the record is in the owner's private notes (S1). The repo gets only
what is generic: fixes to Model Composer, traps, and method.

### R-pk5-1 — Fit

Through the `model` verb (MCP `model` tool) only, so the method is the one an agent will use:
`model new`, `import` of the DC and AC sets, pad and extrinsic network, intrinsic extraction, currents,
charges, gate current, temperature if the data has more than one. Record each step's command and its
report in the private notes. Every place the verb could not do what the GUI could is a product gap,
fixed in this phase or briefed.

### R-pk5-2 — Validate on data the fit never saw

Simulate the loadpull files' conditions exactly: bias, frequency, **source and load impedances at the
fundamental and every stated harmonic**, at the stated reference plane, with the drive swept as the
file sweeps it. Compare:

| Quantity | Tolerance |
|---|---|
| S11 and S22, over the measured bias grid | complex VSWR between model and measurement ≤ 1.2, \|ΔS\| beside it |
| Gain (small-signal region of the sweep) | ±0.5 dB |
| **Output power at compression** | **±0.25 dB** |
| PAE (at the compression point) | ±3 points |

**The compression point is P3dB when the measured sweep reaches 3 dB of compression, otherwise P1dB**,
and the report says which. Input power is not gated. **Reference gain for compression:** the sweep's
peak gain (decided by the owner), because a class-AB bias expands before it compresses and the
lowest-drive gain would then put "3 dB down" at a different drive. `PowerSweepCompression` (PK-4)
measures it this way.

OIP3 and noise are reported, not gated.

### R-pk5-3 — The verdict

**Go**: every gated quantity within tolerance at every loadpull file of that size. **No-go**: stop the
series and report what missed, by how much, and the most likely cause from the fit's own reports (a
dispersion the DC data cannot show, a gate diode the fit did not see, self-heating, the extrinsic
network). Do not tune around a miss.

## Gates

The verdict, with the comparison table, in the private notes and in conversation. In the repo: any
Model Composer fix with its one test on invented data, and the traps.

## When done

`reference process-kits`: the fitting step by MCP call, and every trap met. If the spike found that the
`model` verb needs a capability the GUI has, that is a fix in this phase or a named brief.
