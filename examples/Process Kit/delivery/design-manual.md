# ExampleGaAs — design manual

An invented process, written for circuitRF's Process Kit example. It describes no real process and no real
foundry. A real design manual is the document a process kit is built from; this one is short, but it is laid out as
one is laid out, so the kit's sources (`Sources` in `ExampleGaAs.ctech`) have sections to point at.

All dimensions are in µm unless a unit is given.

## §1 Layers

| Layer | GDS | Purpose |
|---|---|---|
| Metal1 | 1 | First metal: lines, capacitor bottom plates, resistor contacts, FET contacts |
| Metal2 | 2 | Second metal, on air bridges |
| Via | 3 | Metal1-to-Metal2 post |
| Resistor | 4 | Thin-film resistor |
| Cap Dielectric | 5 | Not used by this process |
| Nitride | 6 | Capacitor dielectric mask |
| Substrate | 7 | Die outline |
| Backside Via | 8 | Through-substrate via to the backside metal |
| MIM Metal | 9 | Capacitor top plate |
| MIM Via | 10 | Top plate to Metal2 |
| Line Marker | 20 | Marks a microstrip line for layout-versus-schematic |
| Inductor Marker | 21 | Marks a spiral inductor for layout-versus-schematic |
| Mesa | 30 | Active area |
| Ohmic | 31 | Source and drain contacts |
| Gate | 32 | Gate metal |
| Diode Marker | 33 | Marks a Schottky diode |

## §2 Substrate

Semi-insulating GaAs, 100 thick, εr 12.9, loss tangent 0.0006, thermal conductivity 46 W/(m·K). The backside is gold,
3 thick, and is the ground. Backside vias are plated with 3 of gold and join Metal1 to the backside metal.

## §3 Metals and the resistor film

| Level | Metal | Thickness | Conductivity | Sheet resistance |
|---|---|---|---|---|
| Metal1 | Gold | 3 | 4.1 × 10⁷ S/m | 0.0081 Ω/sq |
| Metal2 | Gold | 3 | 4.1 × 10⁷ S/m | 0.0081 Ω/sq |

Metal2 runs on air bridges 2.55 above the capacitor top plate's level; the air gap is εr 1. Metal1 and Metal2 join
through a gold post.

The resistor film lies under Metal1 and is contacted where Metal1 laps it. Its sheet resistance is **50 Ω/sq**.

## §4 Capacitor

| Item | Value |
|---|---|
| Dielectric | Nitride, 0.2 thick, εr 6.8, loss tangent 0.001, present only under the Nitride mask |
| Top plate | MIM Metal, gold, 0.25 thick |
| Top plate contact | MIM Via, top plate to Metal2 |
| Capacitance density | **301 pF/mm²** |

## §5 Rules

Rules are numbered by level. A rule given here in words only is not checked by the kit's design-rule check; the kit
lists each one as an unchecked rule, with the reason.

| Rule | Text |
|---|---|
| M1.1 | Minimum Metal1 width: 4. |
| M1.2 | Minimum Metal1 space: 4. |
| M1.3 | Metal1 on a mesa only where ohmic lies beneath it. |
| M1.4 | Minimum space from Metal1 wider than 40 to other Metal1: 8. |
| M2.1 | Minimum Metal2 width: 4. |
| M2.2 | Minimum Metal2 space: 4. |
| M2.4 | Where the second resistor film is used, minimum Metal2 space to it: 6. |
| TF.1 | Minimum resistor film width: 2. |
| TF.2 | Minimum resistor length between its contacts: 10. |
| TF.3 | Maximum resistor length between its contacts: 300. |
| TF.4 | Minimum resistor film space: 2. |
| ME.1 | Minimum mesa width: 4. |
| OH.1 | Minimum space between ohmic contacts: 3. |
| OH.2 | Minimum margin of mesa around an ohmic contact: 2. |
| OH.5 | Space between source and drain contacts: exactly 8. |
| GA.1 | Maximum gate finger width across the mesa: 100. |
| GA.2 | Gate length: exactly 1. |
| GA.3 | Every gate crosses a mesa. |
| GA.4 | Gate and ohmic do not overlap. |
| GA.5 | Each gate finger is fed from the gate bus on one side only. |
| BV.1 | Backside via: round, 40 in diameter. Drawn as a polygon, it is at most 40 and at least 36 across. |
| BV.2 | Minimum Metal1 margin around a backside via: 8. |
| CA.2 | Nitride margin beyond the capacitor top plate: exactly 2. |
| CA.3 | A capacitor on a backside via: Metal2 covers at least half the via. |
| DI.1 | Maximum diode anode finger width: 20. |
| DI.3 | Diode contact margin inside the mesa: 1 across the fingers, 0.5 along them. |
| GN.1 | The gate layer draws gates and nothing else. |
| GN.2 | Every cell name is unique across the submitted library. |

## §6 Devices

| Device | Kind | Terminals | Parameters | Measured at |
|---|---|---|---|---|
| FET-A | Depletion-mode pHEMT | G, D, S | NOF, fingers, 2 to 8 in steps of 2 (default 4); UGW, unit gate width, 25 to 100 (default 50) | 4 × 50 |

FET-A's access network at 4 × 50 µm, as the device's model places it round the intrinsic transistor:

| Element | Value |
|---|---|
| Gate, drain and source resistance | 1.8, 2.5 and 1.1 Ω |
| Gate-pad, drain-pad and gate-drain pad capacitance | 15, 25 and 3 fF |

FET-A is measured at 4 × 50 µm, at 25 °C, de-embedded to the device plane:

| File | What |
|---|---|
| `measurements/fet-a_4x50_dciv.mdf` | DC I–V: Vds 0 to 14 V, Vgs −3 to +1 V |
| `measurements/fet-a_4x50_s.mdf` | S-parameters at 36 biases (Vgs −0.8 to +0.1 V, Vds 0.5 to 7 V), 1 to 40 GHz |
| `measurements/fet-a_4x50_10GHz.sat` | A power sweep at 10 GHz, Vgs −0.45 V, Vds 5 V, into 45 + j25 Ω, the second harmonic on 0.85∠−150° |

The measurements are synthetic: circuitRF simulated them from a known device, so a model fitted to them can be checked
against the device they came from.
