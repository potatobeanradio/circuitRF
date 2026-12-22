# DOH-10 — phase 4, output network

**Status: done 2026-12-18 (DOH-10b finished the remainder the same day) — R-doh10-1 to 7 built and gated; R-doh10-8 built
with circuitRF's wBond field solve, no 3D EM; R-doh10-9 as a rule from one HB table; the §8.4 table checked in HB and NOT met
against the note's numbers (see DOH-10b). Wire count and trace width are still a check after the search. See Findings.** Series overview: `brief-doh-0-overview.md`. Needs DOH-5 and DOH-9; uses DOH-8's lead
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

## Findings

Checked once on one laptop, in scratch harnesses outside the repository, against the note's own decks (rebuilt in the
library: same element order, ranges and merit).

**What was built.**
- `src/Doherty/Output.cs`: `Arrangement` (series wires only; series and shunt wires; shunt wires and Cmatch), `OutputPath`
  (Cds, shunt wires to Cshunt with the `Decoupling` part behind it, series wires, Cmatch, the lead as a π of its L and C,
  a shunt C at the lead, `BiasFeed`, then the path's lines), `OutputDesign` (both paths, the common network, the drive laws;
  builds the evaluator's problem). The chain's segments are now in the evaluated network (R-doh10-1); `Element` gained a
  `Custom` kind carrying its own chain matrix. Shunt wires are retuned when Cshunt or the decoupling part changes.
- `src/Doherty/Baseband.cs`: |Z| at each current generator from 1 MHz up, the 1 Ω crossing, the resonances, the RF share in
  the decoupling branch and its cost in points (R-doh10-2, 4).
- `src/Doherty/OutputOptimizer.cs`: `OutputSpec`/`PathTemplate` (what is locked, free, absent), the search (several starts of a
  differential evolution, run in parallel), merit = worst efficiency at the back-off − 25/dB of peak beyond 0.7 dB + 0.15 × mean,
  with optional limits on AM-AM, AM-PM, the baseband 1 Ω frequency, the RF share, and production spread of Cds (R-doh10-6). The
  node is whatever the common network gives, drawn on the Combining node plot beside phase 2's (R-doh10-5).
- `src/Doherty/WireHeat.cs`: series and shunt wire currents from the grid, rms over the signal and at CW peak (R-doh10-7).
- Plugin step **4 Networks**: arrangement and typed room, Cshunt slider with a lock, the baseband network switch per device and
  its parts, bias lines with a length slider per device (and "free"), baseband capacitors, the total shunt L against resonance,
  Optimize and Compare arrangements (success count and spread), the baseband table and a Baseband plot tab, wires and drain feed
  through X9 with their cure, and the 2nd/3rd harmonic impedances. The scoreboard and the efficiency ledger now read the phase-4
  chain; phase-4 parameters are out of `HeavyKey`, so a slider only re-evaluates phase 4.

**Gate: §8.7 absorbed against shunt wires** (9 starts, 130 × 1600, B3 + B1 / B3 + B1 + B7, worst η at 8 dB):

| Main | Band | Absorbed: note / here (starts) | Shunt wires: note / here (starts) |
|---|---|---|---|
| 12.5 mm | B3 + B1 | 76 / 76 (9 of 9) | 76 / 76 |
| 25 mm | B3 + B1 | 75 / 75 | 76 / 76 |
| 50 mm | B3 + B1 | 70 / 70 (4 of 9; note 2 of 9) | 75 / 75 (8 of 9) |
| 12.5 mm | three | 75 / 74 | 75 / 75 |
| 25 mm | three | 73 / 63 at 9 starts, **72 at 27** (1 of 27) | 74 / 74 |
| 50 mm | three | 31 / 31 | 72 / 72, shunt wires 0.82 × resonant |

All met; 25 mm three-band absorption is the hard search the note says it is.

**Gate: §8.7 bias-line length** (8 starts): B3 + B1 no shunt wires 75/75/75/76/72 against the note's 75/75/76/76/72; three bands
no shunt wires 63/64/69/72/63 (note the same); 1.5 × resonance 72/69/65/**29**/30 against 72/69/65/**47**/30; at resonance
63/53/27/28/27 against 63/53/26/28/27. The 30°, 1.5 × row: the note's 47 came from one start in eight (its others 26-27); here all
eight landed at 26-29, inside the note's spread. Met by the spread rule; flagged.

**Gate: §8.10 on the package leads** (6 starts): every cell within a point or inside the note's spread. 25 mm: 75/75, 58 (note 60;
starts 57-61)/72; TO-248-4 75/75, 63/73; CER-780S-4 75/75, 63/72. 50 mm: 0.05 nH 68 (note 64; starts 63-68)/75, 46 with one start
at 62 (note "69 from 1 start in 6", its others 40-49)/72; OM-1230-4 66 (note 68)/75, 44 (note 42)/72; CER-1230S-4 67 (note 64,
starts 63-67)/75, 44 (note 43)/70.

**Gate: §8.7 baseband rows** — feeds at the drain as the note took them: every row to the digit (table A: 76/72/272/233/207/168/
231/450/417 MHz, peaks 297/213/none/939/755/575/670/1007/835 MHz, RF 176/27/15/7/12/27/15 %; Cshunt table 0.96/0.82/0.79/0.77 nH,
198/212/216/217 MHz, 1215 MHz 20 Ω … 613 MHz 3.3 Ω, 74/27/17/12 %, 0.7/0.1/<0.1/<0.1 points, no-network 394/289/239/209 MHz, and
50 pF with 0.5 nH 35 %, 0.16 points; series R 6.5/1.9/0.8/no peak, 166/23/7.8/4.6 Ω, 17/18/184/132 MHz, 0/0.03/0.10/0.18 points;
network off with shunt wires 221/292 MHz; bias lengths 1.9/1.3/0.95/0.63 nH, 74/105/132/179 and 231/263/292/345 MHz; one 90° line
22 MHz 1.9 Ω). The two rows without shunt wires (761/987 MHz) come out only with the feeds at the lead (772/1007 at the drain).
**The tool puts the feeds at the lead** (where they are); the shunt-wire rows then read 2-7 % lower in frequency. Owner question.

**Gate: §8.9 wire cases** (currents from `WireHeat` on the 25 mm main, X9): shunt wires 3.48 A at average, 4.38 A at peak (note
3.5/4.4); series 40 %. Temperatures 150/187, 154/**268**, 157/169, **269** °C against 150/187, 154/268, 157/169, 270: the 8-wire
series array flagged at CW peak only, the 4 × 1.5 mil shunt array at average power. Met.

**Not checked / not built:** the §8.4 drain-harmonic table (HB) and R-doh10-9's cost (the instant evaluator is fundamental-only:
phase 4 shows the harmonic impedances, nothing more); R-doh10-8 (Make physical, Simulate by EM, one wire-array segment for both
paths, ledger row) not started. Wire count and trace width are checked after the search, with the cure, not bounds inside it.

**Permanent tests** (`tests/Doherty.Tests/OutputNetworkTests.cs`, 2, together well under a second; Doherty.Tests now references
src/Design for X9): the baseband impedance of the Cshunt table's 100 pF row; 4 × 1.5 mil shunt wires flagged at average power and
6 × 2 mil not.

**UiSnapshot**, looked at: the 4 Networks step with the arrangement picker, Compare arrangements run (table with success counts),
the Baseband plot with the network on and off (off: Cshunt and the bias lines resonate, the note appears), the bias-line sliders at
30° (main stays below 1 Ω to about 300 MHz), the wires-and-feed table and the harmonics table, and phase 4 on the Combining node
plot.

**Search speed:** one merit ≈ 0.22 ms (7 frequencies × 26 drives). The panel's buttons search 6 starts of 60 × 300: about
6 s per arrangement on this machine; a quick start (30 × 100) is shown until Optimize is pressed.

**Assumed, shown on screen or in the questions:** feeds at the lead; room inside typed; RF limit 30 %; AM-AM limit 3 dB; σ Cds 0;
wire ends 150/110 °C; feed board as §8.9's estimate; lead values of the four §8.10 types (two corrected by package-library.md's
stated factors, two estimates); 2 bias lines of 30 Ω at 90°, 12 pF resonant at the centre, 10 µF.

### DOH-10b

**The int-as-absent defect** (host side): every number a host call reads goes through `PluginValueFormat.TryNumber`, any JSON number
kind; `temperature`, `lineModel` and the new `package` call. Test `OutputNetworkTests.TemperatureCall_IntegerIsANumber` (12 wires
and `startC` as ints solve to the same temperature as doubles).

**The `package` host call** (`src/Design/Plugins/PackageCall.cs`, `plugins.md` §7): a type's leads as the Package component models
them, `solved` false where a lead is the estimate alone (the `-2` types' video leads, every unsolved type), neighbour coupling,
`basis`, the inside (outline, attach area, inner ends, `leadTop`), and with `parts` the room (`PackageInside.Room`). It names the type
as `name`, not `type` (the envelope's key). The plugin dropped its four-type copy: main takes D1's L and C, peaking D2's (CER-780S-4:
0.341 nH, 2.69 pF against the old copy's 0.340 nH, 2.71 pF). Coupling is returned but not put in the chain (k ≈ 0.3 %).

**Room from the package**: "Room inside" now opens on "from package" (the typed choices stay). Each device's dies are one bar along
its drain lead, die length = gate mm × "Die mm per gate mm" (0.1 assumed) plus 0.2 mm between dies, depth 0.9 mm, then a Cshunt bar
and a Cmatch bar of 0.5 mm, 0.2 mm apart and from the lead's inner end. The picked arrangement that does not fit greys Optimize
and gives the reason ("No room: peaking Cmatch, 0.64 mm past the edge of the slug" for TO-248-4 at 0.3 mm/mm); Compare lists it with the reason. A choice's
OPTIONS cannot be greyed by the platform (only whole controls), so the option itself stays pickable.

**Baseband switch by package** (§8.10): `bbMain`/`bbPeak` are now "by package / on / off", "by package" on for a type with video
leads (a lead named V…), off without; on when no package is named (as §8.7 took it). The netInfo says which.

**§8.4 drain-harmonic table in HB** (scratch deck: DohertyHb's ideal 8 dB two-way, 631 W, 40 V, class-B main / class-C peaking,
knee 0.5 V, MaxHarm 8; each drain fed through 1 µH, a Tuner behind 10 µF with Z[1] open, Z[2] = −j·Ropt·tan(φ/2) (a reflection φ
off a short, referred to each device's Ropt, 3.18/2.11 Ω), every other harmonic shorted; 60 drives; average efficiency over a
clipped Rayleigh of 8 dB at each case's own peak; AM-AM = gain spread over every drive):

| 2nd harmonic at both drains | Peak power: note / HB | η at 8 dB: note / HB | Average η: note / HB | AM-AM: note / HB |
|---|---|---|---|---|
| Shorted | 0 / 0 dB (567 W) | 76.8 / 74.5 % | 65.2 / 64.3 % | 0.7 / 0.75 dB |
| 30° off | −0.5 / −0.20 | 76.6 / 72.8 | 64.3 / 63.1 | 0.8 / 0.83 |
| 60° off | −1.4 / −1.02 | 74.9 / 66.2 | 62.0 / 59.6 | 1.5 / 1.49 |
| 90° off | −2.0 / −1.68 | 72.2 / 61.4 | 59.3 / 56.6 | 2.1 / 2.14 |
| Combiner only | −2.7 / −1.08 | 67.0 / 65.7 | 55.3 / 62.3 | 2.8 / 1.55 |

±φ give the same numbers to 0.01 dB. **Not met**: AM-AM agrees to 0.05 dB in the four φ rows, but the shorted row is 2.3 points
low at 8 dB, the φ rows cost more efficiency and less power than the note's, and "combiner only" costs far less. The note's deck
for this table is not among its saved decks, and it does not say what the angle is referred to; with Γ referred to Ropt/2 or
Ropt × 0.3 the rows move the other way (90°: 67.6 / 72.1 % at 8 dB). Values left as the note has them; owner question.

**R-doh10-9, the rule**: `DrainHarmonics` stores the cost in average-efficiency points against |X₂|/Ropt from the same HB deck
(0.08 → 0, 0.134 → 0.2, 0.173 → 0.3, 0.268 → 1.2, 0.3 → 1.5, 0.5 → 3.9, 0.577 → 4.7, 1 → 7.7, 1.5 → 9.4, 2 → 10.2, 3 → 10.9,
5 → 11.2, 10 → 11.5; from Γ referred to Ropt, Ropt/2 and 0.3 Ropt). The harmonics table gains "2nd, pts" (|Z|, so a resistive part
is priced as a reactance). **A note appears only when the network costs a point or more beyond Cds alone** (Cds alone is ≈ 9
points on every design: a note there would always fire). Chosen over an HB check from a button because it is instant and the
evaluator's devices are ideal anyway; phase 5's HB with models is where the real number comes from. Default design: main 2,
peaking 1 point beyond Cds at 1805 MHz.

**R-doh10-8, Make physical** (button "Make physical, simulate", needs a package type): every wire array of both paths in ONE
wBond — geometry from the room check (die top 0.1 mm, cap top 0.15 mm, lead top from the package; wires across the die width,
shunt wires offset half a pitch), staged with an S-parameter `.cnl` and run through the `simulate` host call; the wBond's own
field solve keeps the coupling between all arrays. Each array's loop height is sized to the network's inductance by a secant on
the coupled solve (0.1 to 2 mm, ≤ 8 solves, 4.4 s on the button); one that cannot reach it is marked ✗ with the way to go. The
table shows length, loop, network nH, wBond nH and each array's strongest coupling; the efficiency ledger gains "wires made
physical (wBond)" from the evaluator with the wBond self values (coupling between the paths is shown, not evaluated: the star
network has independent paths). Default design, CER-780S-4-2 quick start: series wires reach no lower than 0.18 nH against the
quick start's 0.05 nH, shunt wires no higher than 0.50/0.37 nH against 0.88/2.12 nH at 2 mm loops; ledger 34.8 % against 48.9 %.
**No 3D EM**: the platform refuses EM runs from a plugin ("EM runs are placed and run by the user", `plugins.md` §7), and a 3D view
of the package with its wires needs DOH-12's Place; no dry run was possible from the plugin. "Old and new overlaid" is the table
and the ledger row, not a plot.

**Not done**: wire count and trace width as limits inside the search (still a check after it, with the cure).

**UiSnapshot**, looked at: step 4 with CER-780S-4-2 (lead from the host call, "Baseband net by package: on, video leads"),
TO-248-4 with 0.3 mm/mm dies (Optimize greyed, "No room: peaking Cmatch, …", baseband off), the harmonics table with its cost
column and the two notes, and Make physical's table, warnings and ledger row.

## For DOH-11

- `OutputSpec`/`OutputOptimizer.Build` is the output half to solve with the input; its merit takes the evaluator's grid, so a
  joint solve can replace `Judge` with the level-1/2 evaluators (today phase 4 uses ideal devices with Cds in the network).
- Remaining here: wire count and trace width as search limits; coupling between the paths in the evaluator (the star network
  has independent paths; phase 5's HB with the wBond in the circuit keeps it); the 3D EM of the wires and package (DOH-12's Place
  makes the cells, then the user runs it); the §8.4 table's disagreement with the note (owner).
- `Networks.Parts` is the inside placement DOH-12's Place can start from; `PackageCall` gives the package frame it uses.
