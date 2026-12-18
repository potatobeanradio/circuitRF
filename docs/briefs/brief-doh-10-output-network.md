# DOH-10 — phase 4, output network

**Status: written 2026-12-17, not started.** Series overview: `brief-doh-0-overview.md`. Needs DOH-5 and DOH-9; uses DOH-8's lead
model where it exists and the component's estimates until then. §15 questions 5 and 12 are assumed as the note states.

Read: `docs/design/doherty-designer.md` §6.6, §7.1, §8.2 to §8.4, §8.7, §8.9, §8.10, D-10, D-11, D-13; `docs/design/match.md` and
`src/Core/Match` (networks that absorb Cds); `docs/design/wbond.md`; DOH-7's report.

## Why

This is where a Doherty is usually won or lost: the output network from the dies to 50 Ω, designed as one network (D-10), with Cds,
wires, the package, the combining node and the bias feeds in it. The note's checks show that the right arrangement depends on die size
and band count, that a bias line can be worth 9 points, and that a network which looks excellent can burn its wires or starve the
signal bandwidth. All of that has to be in the search, not found afterwards.

## What to build

**R-doh10-1. The arrangements of §8.7**, as templates of the chain: series wires only; series and shunt wires; both with Cmatch. **The
designer picks one** and the choice is kept (D-11). On request the others the package allows are optimized beside it, with how often the
search succeeded, and a note says when another is clearly better. Nothing switches by itself.

**R-doh10-2. The DC block and the baseband network** (§8.7): Cshunt per device, 100 pF at first, slider 50 to 200 pF, lockable or
free; shunt wires retuned when it changes. The decoupling part as C, series resistance and self-inductance or self-resonance, 10 nF at
first, **its added series resistor, 0 to 1 Ω, 0.5 Ω at first**, and the inductance to it. **A switch per device** turns the baseband
network off, keeping its values; its default follows the package (§8.10). The RF current in the branch and its cost in efficiency are
shown, and **the limit on it is the designer's**.

**R-doh10-3. Bias lines** (§8.7): segments at any lead or at the combining node, one or two lines, length, width, the RF capacitor
(12 pF at first, and the inductance that makes it series-resonant at the band is computed, with a warning when the part typed resonates
elsewhere), and a list of baseband capacitors (10 µF at first). Length opens at 90°, is a slider and a free variable, separately for
main and peaking. The **total shunt inductance at each drain against the resonant value** is shown, so shunt wires and bias line are not
tuned against each other blindly.

**R-doh10-4. Baseband impedance** at each current generator from DC to the widest carrier spacing, with resonances marked, as a plot
and as a bound on the optimizer (D-7).

**R-doh10-5. The combining node** (§6.6) stays a variable of the optimizer, real or complex, shown on its plot.

**R-doh10-6. The optimizer** of §8.2 steps 2 to 5, on the evaluator: several starts with their spread shown; score by average efficiency,
peak power, AM-AM and AM-PM, not impedance match; limits on gain spread, AM-PM and overdrive; production spread in the score; loss from
step 4.

**R-doh10-7. Temperature and current as bounds** (D-13, §8.9): minimum wire count and trace width from the currents at average power,
through X9. The worst array and trace on the scoreboard, CW at peak one click away, each with its cure.

**R-doh10-8. Physical segments and EM** (§8.3): Make physical, Simulate by EM, old and new overlaid, a ledger row. All wire arrays of
both paths in one segment, so their coupling is kept.

**R-doh10-9. Harmonics at the drains** (§8.4), tracked from the first real network, a note only when they cost something.

## Gate

Checked once in a scratch harness, numbers in the findings. **Permanent tests, two**: the baseband impedance of one row, and one wire flagged at average power. The note's tables, each within 1 point where it is a single number and within the spread of starts where it is a search:

| Section | Case |
|---|---|
| §8.7 | Absorbed against shunt wires at 12.5, 25 and 50 mm, two and three bands |
| §8.7 | Baseband rows: Cshunt 50 to 200 pF, inductance to the decoupling part, series resistance 0.02 to 1 Ω, network off with and without shunt wires |
| §8.7 | Bias-line length 90° to 20°, with and without shunt wires |
| §8.10 | The same comparison on the package leads |
| §8.9 | The 25 mm main's wire cases: 8 series wires flagged at CW peak only, 4 shunt wires of 1.5 mil flagged at average power |
| §8.4 | The drain-harmonic table |

UiSnapshot of the arrangement picker, the baseband plot with the switch off and on, and the bias-line slider.

## Out of scope

The input network and joint input-output solve (DOH-11), placing the circuit (DOH-12).
