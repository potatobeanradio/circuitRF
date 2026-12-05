# Brief PK-6 — transistor families, scaling, and their artwork

**Series:** PK (`brief-pk-0-overview.md`) · **Tag:** `R-pk6-n` · **Depends on:** PK-2, PK-3, PK-5 (go)

## Why

PK-5 fits one size. A process offers families — layout variants (microstrip-style with source vias,
coplanar-style with airbridged sources), depletion and enhancement modes, a switch FET — each declared
in the handbook as scalable in **finger count and unit gate width**, with validated sizes. A composed
FET today scales by finger count only (`PeripheryScaling`: `fixed`, `perFinger`, `perFingerInverse`).
And no PCell draws a multi-finger FET, so a fitted device cannot be laid out, checked or EM-solved with
its surroundings.

## Scope

### R-pk6-1 — Unit-width scaling

Add the scaling the handbook's interface needs: currents and charges with total periphery, gate
resistance with unit width (a finger's resistance grows with its length) and inversely with finger
count, the manifold and pad parasitics fixed or per finger. Fit across the validated sizes **jointly**
where the data allows, so the scaling rules are fitted rather than assumed. Model Composer's design note
gets the rules; one test on an invented device of known scaling.

### R-pk6-2 — Every declared family

Each family the handbook declares becomes a `Devices` entry with its `.cmodel`, fitted and validated as
PK-5, against the PK-5 tolerances at every size the loadpull data covers. A size or family that misses is
recorded in the private notes and its `Devices` entry says so in `Description`; it is not dropped.

### R-pk6-3 — The FET PCell

A multi-finger FET generator in `src/Design/Layout/PCells`, parameterised by fingers and unit width and
drawn entirely from the technology: gate, ohmic and active layers, finger pitch and gate-to-ohmic spacing
from the DRC rules, source connection by airbridge or by through-substrate via (two variants), gate and
drain manifolds, the reference-plane pads the model was fitted at. The rules PK-3 classified as `Prose`
for FETs ("fingers are fed from one side", fixed gate shapes) are what the generator enforces by
construction. The device's `Layout` names it. EM port placement follows the MMIC PCells' rules (pins on
base metal at an edge).

### R-pk6-4 — Switch FET and diode

A switch FET (on and off states, as the handbook's switch data defines) and a Schottky or PN diode where
the process has them, through Model Composer's existing paths or a circuitRF diode model fitted to the
diode DC-IV and S-parameters.

## Gates

- **R-pk6-5** — on the invented process: a FET of a size between two fitted ones simulates and the
  scaling test passes; the PCell draws it DRC-clean and LVS-clean against its schematic.
- Privately: the PK-5 table for every family and size with data, in the owner's notes.
- UiSnapshot of a placed FET in the layout editor, inspected.

## When done

`reference process-kits`: fitting a family, the scaling rules, the PCell's parameters.
`docs/design/model-composer.md`: the unit-width scaling section.

## Status (2026-12-04)

- **R-pk6-1 done.** Three rules (`perPeriphery`, `perPeripheryInverse`, `perWidthPerFingerInverse`), an instance `W`
  through elaboration, Harmonica and the Verilog-A writer, and `model scale`, which chooses each network value's rule
  from separately fitted sizes. `model validate <size.cmc> --model <family.cmodel>` validates at that size.
- **R-pk6-3 done.** `FetPCell` (`FET`), drawn from a device's `Artwork` and the design rules, in the `Via` and
  `Airbridge` variants. A placed kit device whose `Devices` entry names it is drawn by it, and LVS types it as its part.
- **R-pk6-5 met on the invented process** (`Pk6TransistorFamiliesTests`): 4 × 75 µm, between the validated 2 × 50 and
  4 × 100, simulates; the scaling test passes; the layout is DRC- and LVS-clean. UiSnapshot of the placed FET inspected.
- **R-pk6-4 done (2026-12-05).** A switch FET is the FET generator plus Model Composer's existing `Symmetry: Exchange`
  fit. A diode is a Model Composer `Diode` document: one `diode` step fits the `Diode` card and its extrinsics to DC-IV
  and multi-bias S, `model validate` checks it, and Export writes a two-pin cell (`src/Design/RESOLVED.md`). Run on the
  private kit's Schottky and PN diodes; the results are in the owner's notes.
- **R-pk6-2 done privately (2026-12-05).** Every family the private kit's handbook declares has a `Devices` entry, every
  size its loadpull covers fitted and validated through the verb against the PK-5 tolerances; the misses are in the
  owner's notes and in each entry's `Description`, none dropped; a family whose data cannot pose the transistor fit is
  recorded unfitted, with the reason. What it showed about the product:
  - One `MultiBias` network fit from the stock start can stop short of its minimum: a second fit, starting from the
    first one's values, lowers the cost further, and from the stock start one size fell into a degenerate network
    (a large source resistance, a vanishing gate resistance) whose DC then failed. The recipe repeats the fit until
    the cost stops falling and starts it from a fitted neighbour.
  - A set that starts at a drain voltage well above zero identifies no network: fitted free, every resistance ran to
    its bound. The recipe holds the network of the same device's fit from a set with cold points.
  - The large-signal result moves by a few tenths of a dB between fits whose networks differ only in their last
    digits, which is comparable to the gain tolerance itself.
