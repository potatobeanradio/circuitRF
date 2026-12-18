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
