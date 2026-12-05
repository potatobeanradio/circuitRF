# Brief PK-8 — user pages, design note and an example process kit

**Series:** PK (`brief-pk-0-overview.md`) · **Tag:** `R-pk8-n` · **Depends on:** PK-7

## Scope

### R-pk8-1 — The example

An example process kit for an **invented** process, shipped under `examples/` with a workspace on it:
a two-metal GaAs process with sourced values, stated values that agree, a handful of unchecked rules,
and one FET family. The FET's "measurements" are **generated from a known model** (DC-IV, multi-bias
S-parameters, a loadpull power sweep at a non-50 Ω load with a stated second-harmonic load), so the
fit has a right answer and the example shows the whole path — measurements in, fitted model out,
validation against held-out loadpull — on data anyone may redistribute. The workspace holds a single
amplifier stage on that FET with MMIC passives, set up for DC, S-parameters, HB and loadpull. Nothing in
it may resemble a real process (S1); `examples.json` and the examples README describe it.

### R-pk8-2 — User pages

A user page, "Building a process kit from a foundry's documents": what a delivery holds and which parts
circuitRF uses, the steps, the checks, what the fitted transistor is and is not (it is circuitRF's model
of the foundry's measured devices, not the foundry's sign-off model), and how to keep a kit private
(it is built from licensed documents and stays with the licensee). Link it from the Model Composer and
technology pages. Regenerate only the edited pages.

### R-pk8-3 — Design note

`docs/design/process-kits.md`: the decisions D1–D6 as built, the `.ctech` process fields, the
validator's rules, the reference-versus-copy decision from PK-2, the rule-kind coverage method from PK-3,
the scaling rules from PK-6, and the agent acceptance method from PK-7.

## Gates

- The example opens, `check` is clean but for the stated warnings it demonstrates, and its benches run.
- The example's fitted FET meets the PK-5 tolerances against its own generated loadpull.
- UiSnapshot of the example's schematic and layout, inspected.
