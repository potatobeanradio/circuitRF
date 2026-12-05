# Process Kit

A process kit built from a foundry's documents, and an amplifier stage designed on it. The process is **invented**: a
two-metal GaAs process called ExampleGaAs, with one transistor, FET-A. Nothing in it describes a real process, so all of
it can be read, changed and passed on. A real kit is built from licensed documents and stays with the person who
holds them; this one shows the same path on files anyone may have.

The kit's "measurements" are synthetic: circuitRF simulated them from a transistor whose equations are known. That is
what makes this example checkable, because the fitted model can be compared with the device it came from.

## What is here

| Folder or cell | What it is |
|---|---|
| `delivery/` | What a foundry hands over: `design-manual.md`, the process's layers, stack, rules and devices, and `measurements/`, FET-A's DC-IV, multi-bias S-parameters and a power sweep |
| `ExampleGaAs/` | **The process kit.** `ExampleGaAs.ctech` is the technology, with every value's source; `models/fet-a.cmodel` is the fitted transistor; `fits/fet-a_4x50.cmc` is the Model Composer document that fitted it; `Devices/FET-A` is the transistor published as a part |
| `Amp` | A one-stage 10 GHz amplifier on FET-A, drawn with the process's MMIC passives, with its layout |
| `Amp Bench` | DC, S-parameters 1–40 GHz and a harmonic-balance drive sweep of `Amp` |
| `FET Loadpull` | FET-A alone over 37 loads around the power sweep's load, each driven to 3 dB compression |

The workspace references the kit rather than copying it: its technology is `ExampleGaAs/ExampleGaAs.ctech`, and the
library palette shows FET-A under the kit's name. Open `ExampleGaAs.ctech` from the project tree to see the process, or
run `circuitrf explain ExampleGaAs/ExampleGaAs.ctech --sources` to see where each value came from.

## From the documents to the kit

The steps are those of *Building a process kit from a foundry's documents* in the user documentation; here is what each
gave on this process.

**1. The technology.** File ▸ New ▸ Process Kit… started the kit from the shipped two-metal GaAs technology. The
layers, the stack, the materials and the rules were then set from the design manual, and each value given its source,
for example `Design manual (delivery/design-manual.md) §4, capacitor table`. All 80 of the process's values have one.

**2. The stated values.** The manual states four values circuitRF can also work out, and the kit records them under
`Stated` so that `check` compares the two:

| Stated | Manual | From the stack |
|---|---|---|
| MIM capacitance density | 301 pF/mm² | εr 6.8 over 0.2 µm: 301 pF/mm² |
| Resistor sheet resistance | 50 Ω/sq | the film's own value |
| Metal1 and Metal2 sheet resistance | 0.0081 Ω/sq | 3 µm of gold at 4.1 × 10⁷ S/m: 0.0081 Ω/sq |

**3. The rules.** 21 of the manual's rules are design-rule checks. The other 7 are listed in the kit as unchecked, each
with the reason: two no rule kind can state (OH.5, DI.3), two that apply only with an option (M2.4, CA.3), two written
as prose (GA.5, GN.1) and one that is not geometry (GN.2). OH.5 and GA.5 are drawn right by the FET's layout generator,
so they hold anyway.

**4. The transistor.** `fits/fet-a_4x50.cmc` reads the two fit files straight from `delivery/measurements/`, in the
foundry's own multi-bias format. It de-embeds to the device plane with the classic single-shell network: its three
inductances are fitted by the multi-bias method, and its resistances and pad capacitances are typed from the manual's
§6. It then fits ANN drain and gate currents to the DC-IV, and ANN charges to the S-parameters:

| Fit | Result |
|---|---|
| DC-IV | drain current within 0.08 % RMS of its range |
| S-parameters, 36 biases | median \|ΔS\| 8 × 10⁻⁴; S11 and S22 within VSWR 1.05 of the data |
| Lg, Ld, Ls | 29.9, 35.1 and 6.01 pH; the device they came from has 30, 35 and 6 pH |

**5. The validation.** The power sweep was **not** used in the fit. It is the held-out check, at 10 GHz, Vgs −0.45 V and
Vds 5 V, into 45 + j25 Ω with the second harmonic on 0.85∠−150°:

| Quantity | Model against the sweep | Tolerance |
|---|---|---|
| Small-signal gain | +0.00 dB | ±0.5 dB |
| Output power at 3 dB compression | +0.02 dB | ±0.25 dB |
| PAE at 3 dB compression | +0.16 points | ±3 points |
| S11 and S22 at the sweep's bias | VSWR 1.05 at most | ≤ 1.2 |

The device record in the technology carries the same sentence, so it is seen wherever FET-A is.

**6. The part.** File ▸ Export to Library… published the model as `Devices/FET-A`, with the FET layout generator for its
artwork and the size it was measured at, 4 × 50 µm, as its validated size.

**The DC-IV reaches −3 V to +1 V on the gate and 14 V on the drain on purpose.** The first fit stopped at the
S-parameters' bias range and met every small-signal check, then read the held-out power sweep's output at 3 dB
compression 0.6 dB high: at full drive the gate and the drain swing far beyond the small-signal biases. A model is
only checked where its data reaches. Measure the I–V out to the whole swing at the bias you will run at.

## The amplifier

`Amp` is a single stage at 10 GHz on a 4 × 50 µm FET-A, biased at Vgs −0.45 V and 5 V on the drain. The gate is matched
through a series MIM capacitor and a shunt spiral to a decoupled gate supply. A 25 Ω film resistor in series with the
gate and a 50 Ω film in the gate feed keep it stable from 1 to 40 GHz. The drain goes out through a shunt spiral to a
decoupled drain supply and a small series MIM capacitor.

![The amplifier's schematic: the input line, a series capacitor, a tee to the gate bias spiral, a series resistor into FET-A, and the drain through a tee to its supply spiral and out through a capacitor.](pictures/amp-schematic.png)

Its layout was made by Design ▸ Update Layout from Schematic. All 16 connections but the ground are joined copper to
copper; the ground returns through the three backside vias. The layout is clean under the kit's design-rule check, and
LVS against the schematic reports no error.

![The amplifier's layout: the long input line from the left, the input capacitor, the gate spiral hanging below its tee, the four-finger FET at the centre over its source via, and the drain spiral, output capacitor and output pad to the right.](pictures/amp-layout.png)

| Bench | Result |
|---|---|
| `Amp Bench`, DC | drain current 11.5 mA |
| `Amp Bench`, S-parameters | at 10 GHz S21 8.9 dB, S11 −15.1 dB, S22 −6.2 dB; μ above 1 from 1 to 40 GHz |
| `Amp Bench`, harmonic balance | 8.9 dB small-signal gain; 17.7 dBm output at 1 dB compression, 19.0 dBm at 3 dB; peak PAE 43 % |
| `FET Loadpull` | into 45 + j25 Ω, 22.3 dBm at 3 dB compression; the most power on the grid, 22.9 dBm, into 30 + j7 Ω; the best PAE, 67 %, into 78 + j48 Ω |

The stage is a demonstration of the kit. Its output is matched for gain rather than power, which is why it compresses
about 3 dB below what the loadpull finds for the bare device.

## The warnings that stay

`circuitrf check` on the workspace reports no errors and 9 warnings. Each is here on purpose:

- **7 rules of ExampleGaAs are not checked** (on the layout). This is step 3 above. The kit lists them rather than
  dropping them, so the check says so every time it runs.
- **Ambient temperature 25 °C** (on each bench). The model was fitted at 25 °C, and each bench sets `temp = 25` so it runs
  there. Without that it would run at 26.85 °C, a degree and a half from its data.
- **A one-temperature model at 26.85 °C** (on `Amp` and on the part's own schematic). Checked on their own, without a
  bench, these sub-cells run at the nominal temperature. Placed in a bench they run at the bench's 25 °C.
- **No analysis will dispatch** (on `Amp`, the part's schematic and the fit's network). They are cells placed in other
  designs, not test benches.
- **Global `temp` could not be resolved** (on the part's schematic): the same nominal temperature, said the other way.

**The backside via is round.** Ground vias in circuitRF are discs, so the manual's BV.1 is a round via 40 µm across.
Drawn as a polygon, a disc is a little narrower across its flats than its diameter. BV.1 is therefore two checks, at
most 40 µm and at least 36 µm, and the kit sets its default via drill and pad (40 and 56 µm) so that every via placed
on it passes both checks.

## Settings chosen for this example

| Setting | Here | A real job |
|---|---|---|
| Measured sizes | One, 4 × 50 µm | Two or three sizes, so the scaling is checked rather than assumed |
| Temperatures | 25 °C only | Two or more, for a model that knows its own temperature |
| Fit data | DC-IV and S-parameters at 36 biases | Also pulsed I–V where the device traps or heats |
| Validation | One power sweep at one load | Loadpull at several loads and frequencies, and two-tone data |
| Network | Three inductances free, the rest typed from the handbook | Every value free that the data determines |
