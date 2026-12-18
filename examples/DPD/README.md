# DPD

Digital predistortion of the 48 V GaN power amplifier from the Envelope example, driven by the same
NR 20 MHz carrier (30 kHz subcarriers, 64QAM). The FET and the amplifier are the same sub-cells; the
bench adds one **DPD** analysis (`DPD1`) next to the envelope analysis it measures with (`ENV1`,
disabled here so Simulate runs only the DPD).

## How the DPD analysis runs

`DPD1` reads the MOD_Source `SRC1` as the reference signal (node A) and the IProbe `Iout` as the
output (node B). Each learning iteration is one run of `ENV1`'s envelope engine with the
predistorted signal played by `SRC1`:

1. **Reference.** Crest-factor reduction to `Cfr = 8` dB PAPR (the Signal Designer's peak
   cancellation), then a smooth raised-cosine band limit just outside the occupied band, so the
   reference has no step at the band edge. The DPD runs at `Rate = auto` = 245.76 MS/s (12 x the bandwidth).
2. **Drive.** `Drive = compression`: a probe run reads the AM-AM, the output power at `Comp = 4` dB
   gain compression is found, and the drive is set to that power minus the signal's PAPR.
   `Drive = pin` uses a stated input power and `Drive = pout` lands near a target output power in one step.
3. **Learning.** `Learning = ILA` fits a memory polynomial (`Model = MP`, `K = 9`, `M = 4`) on the
   output and copies it in front, keeping the best iteration by validation NMSE. `ILC` finds the
   best input sample by sample: the bound any model can reach.
4. **Correction bandwidth.** `CorrectionBW = full` (default) corrects across the whole DPD rate and
   gives a smooth spectrum. A bandwidth (for example `60e6` for the channel and ACPR1, `100e6` for ACPR2)
   leaves the distortion outside it as the PA makes it.

## DPD_NR20

| Cube | Shows |
|---|---|
| `DPD1.PSD` | output spectrum, no DPD and DPD (`state` axis) |
| `DPD1.PSD_ref` | the reference x G and the predistorted input u G |
| `DPD1.ACLR`, `DPD1.EVM_pct` | channel power, ACPR1/2 L/U and EVM, both states |
| `DPD1.Pin_dBm`, `Pavg_dBm`, `Gt_dB`, `DE_pct`, `NMSE_dB` | power, gain, drain efficiency, NMSE |
| `DPD1.Const`, `DPD1.ConstRef` | the received constellation, both states, and the ideal points |
| `DPD1.ConstIn`, `DPD1.EVMin_pct` | the constellation and EVM against the input signal's own symbols (CFR error taken out) |
| `DPD1.EVM_all_pct`, `EVMin_all_pct`, `ACLR_all`, `Const_all`, `ConstRef_all`, `ConstIn_all` | the same for the whole signal: every carrier's symbols together, the total power and the worst carrier's ACPR |
| `DPD1.AMAM`, `DPD1.AMPM` | mean gain and phase vs instantaneous input power |
| `DPD1.AMAM_Gain_dB`, `AMPM_Phase_deg` over `AMAM_Pout_dBm` | gain and phase of single samples vs instantaneous output power |
| `DPD1.CCDF`, `PAPR_dB` | CCDF of x, u and the outputs |
| `DPD1.ACPR1_iter`, `NMSE_iter`, `EVM_iter`, `Pout_iter` | the learning per envelope run |
| `DPD1.Coeffs` | the model's coefficients |

`DPD_NR20.cdd` shows this bench's result, or the result picked in its source list. Tab *Before and after DPD*: the spectrum, EVM, channel power and ACPR, the constellations with their EVM above (before, after, and after DPD normalized to the input signal), ACPR1 / NMSE / EVM
against the learning iteration, and AM-AM / AM-PM sample by sample. Tab *Power and CCDF*: power, gain, efficiency, CCDF and the
mean AM-AM / AM-PM.

Headless:

    circuitrf dpd DPD_NR20/schematic/DPD_NR20.csch -o DPD_NR20.npy
    circuitrf dpd DPD_NR20/schematic/DPD_NR20.csch --key Model=GMP --key CorrectionBW=100e6 -o gmp.npy

On this amplifier (P4dB about 39.5 dBm, drive about 29.7 dBm average) ACPR1 goes from about
-25.5 dBc to about -85 dBc and EVM from about 10 % to about 2 % in three ILA iterations.

## DPD_Sweep

`DPD_NR20` with the target output power as a variable: `DPD1` uses `Drive = pout`, `Pout = Pset`, and the parametric sweep
`DPD1_sweep_Pset` runs the whole DPD at `Pset` = 24, 26, 28, 30 and 32 dBm. Every result gets `Pset` as its first axis
(`DPD1.ACLR`, `DPD1.PSD`, ...). Any numeric DPD setting can be swept this way: write a variable in its field, for example
`K = order`, and sweep `order`.

    circuitrf dpd DPD_Sweep/schematic/DPD_Sweep.csch -o DPD_Sweep.npy

Two carriers: see the example workspace *DPD Two Carriers*.
