# DOH-9 — trace temperature, and a host call for wire and trace temperature

**Status: written 2026-12-17, not started.** Series overview: `brief-doh-0-overview.md`. A circuitRF feature in its own right; the
tool uses it from DOH-10. §15 question 13 (the trace limit) is assumed at 40 °C above the baseplate until answered.

Read: `docs/design/doherty-designer.md` §8.9; `src/WBond/Thermal/WireConductiveBalance.cs` and how wBond reports `WireTemp` from DC,
HB, loadpull and envelope runs; `src/Design/Layout/Pdn/PdnViaCurrentLimit.cs`; the microstrip line models (`MLIN` and its family);
the meshed 3D thermal run (`docs/design/em-3d.md`, Thermal).

## Why

circuitRF computes bond-wire temperature but has no quick calculation for a board trace. An optimizer free to use narrow
high-impedance lines and drain feeds will propose ones that overheat: a 0.5 mm drain feed rises an estimated 91 °C in a CW test at
peak (§8.9). Any board design would use this, not only the Doherty tool.

## What to build

**R-doh9-1. A trace temperature model** in `src/Core` or `src/Design`: conductor loss (with skin effect and roughness) and dielectric
loss per length, from the currents along the line, against conduction through the board to the baseplate with the heat spreading under
the trace. Inputs: the line's geometry and substrate, the board's thermal conductivity, the baseplate temperature. DC, fundamental and
harmonics are added as heat.

**R-doh9-2. Reported by every microstrip line part** after a DC, HB, envelope or loadpull run, the way wBond reports `WireTemp`: peak
temperature along the line and where it is. **The current used is the highest along the line**, which on a mismatched line or a stub is
well above the average.

**R-doh9-3. X9, a host call**: geometry, materials and currents in, temperatures out, for wires and for traces, from the same code as the
components. Reachable from a plugin, the CLI and MCP.

**R-doh9-4. Docs**: the user page of each line part, with the assumptions and when to use the 3D thermal run instead.

## Gate

Checked once; the 3D thermal comparison is run by hand, not in a test. **One permanent test**: one line's rise at DC against its recorded value.

- §8.9's trace table (0.2 to 2 mm, 40 °C rise) reproduced within 10 %.
- **Against the 3D thermal solver**, a 0.5 mm and a 2 mm line on 0.5 mm board at DC: within 15 % on the rise. If not, the model is
  corrected, not the tolerance. This comparison is the reason the model can be trusted.
- §8.9's wire table reproduced through X9.

## Findings

**Gate 1, §8.9's trace table** (35 µm copper, εr 3.5, k 0.6, 85 °C plate, 40 K rise). Model against the note, DC / RF (2 GHz
peak): 0.2 mm 3.05 / 1.23 A (+5.2 % / +2.5 %); 0.5 mm 5.85 / 2.13 A (+2.6 % / +1.3 %); 1 mm 10.15 / 3.52 A (+2.5 % /
+3.6 %); 2 mm 18.52 / 6.28 A (+2.9 % / +4.7 %). All within 10 %; §8.9 is unchanged.

**Gate 2, the 3D thermal solver.** A 16 mm line on an 18 × 12 mm, 0.5 mm board over a 1 mm plate held at 85 °C, carrying
the heat the model says gives a 40 K rise (40 K × G'th × length, as a fixed heat source on the trace):

| Line | Heat | 3D peak rise | 3D mean rise | Model | Mesh, solve |
|---|---|---|---|---|---|
| 0.5 mm | 0.761 W | 39.09 K | 38.15 K | 40 K (+2.3 %) | 71,583 order-2 tets, 118,203 unknowns, PCG+AMG 718 iterations, 381 s, 0.79 GB |
| 2 mm | 1.909 W | 39.12 K | 38.18 K | 40 K (+2.2 %) | 20,621 tets, 32,597 unknowns, 75 s, 0.28 GB |

Within 15 %, and on the hot side, as the model's missing axial and air paths predict. The coupled electrothermal run (a
current through a port, copper heating itself) was tried first, twice, and stopped by the watchdog at 15 min each (485k
elements / 3.7 GB, then 119k nodes / 1.9 GB, a Debug build). The fixed-heat run tests the conduction path, which is the
model's claim; the copper's own heating is the closed form either way.

**Gate 3, §8.9's wire table through X9** (gold, die end 150 °C, other end 110 °C, current that reaches 225 °C), DC / 2 GHz
peak: 1 mil 1 mm 1.22 / 0.98 A; 1 mil 2 mm 0.61 / 0.49; 1.5 mil 2 mm 1.37 / 0.91; 2 mil 1 mm 4.86 / 2.83; 2 mil 2 mm
2.43 / 1.42; 2 mil 3 mm 1.62 / 0.94. Every entry within the note's rounding (largest +5 %, 0.94 against 0.9).

**The permanent test** (`TraceTemperatureDcTests`): 0.5 mm, 30 mm, 4.2 A DC, rise 19.383 K; 60 ms.

**Kth from the technology.** The series conductivity of the dielectrics under the strip is injected as `Kth` when every
one names a material with a conductivity. None of the shipped technologies does: their dielectric layers state εr inline,
and the one that names a material names one without k. So no shipped example gains a cube and no result changes; a
scratch copy of a shipped workspace whose dielectric material was given k 0.69 extracted `Kth=0.69` on every line and
reported `TraceTemp` from a DC run with no warning. Parts that do not read `Kth` (MTPD in that bench) ignore it silently,
as they do `Roughness`.

**The parts added after the first pass**, checked once (same board, 85 °C plate):
- MCLIN, 0.5 mm strips 0.5 mm apart, 30 mm, 4.2 A DC: 19.38 K in one strip (the same as a lone MLIN), 23.94 K in each
  when both carry it. MCLINN, three such strips all at 4.2 A: 28.55 K in the middle one.
- MKLOPF 50 to 20 Ω, 20 mm, 3 A DC: 2.77 K at the 50 Ω end; a uniform 1.03 mm MLIN 2.98 K.
- RF, 20 V matched at 2 GHz on a 0.5 mm line: MLIN 0.60 K; MCLIN's strip with the other 10 mm away 0.58 K.
- MRADIAL, `W` 0.5 mm, `Ro` 6 mm, 60°, 20 V at 2 GHz: 0.338 A, 0.63 K at the narrow end.

There is no separate open or short stub part: an open or shorted MLIN reports as an MLIN does.

**Left for later.** Heat crossing a coupled line's gap is modelled only through the board. A two-tone loadpull reports
NaN. Nothing yet reads the board's conductivity from a layer that states εr inline without naming a material.
