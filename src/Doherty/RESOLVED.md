# `src/Doherty` — findings

## Gain, and the resonances of a device in its package (2026-12-27)

- **Where the gain went.** 13.9 dB was left of a main path at average power. The coupling between the gate and drain wires cost 2.3 dB (39 pH between G1 and D1 acts, through gm/Cgs, as
  several ohms in series with a gate that has a few tenths), and the die model much of the rest: its Cgd rose with drain voltage where a real one falls. Check Cgd(Vds) and Cgs(Vgs) of a
  model before believing a gain.
- **K is the same behind any lossless match**, so a resonance only moves the frequency at which the feedback is presented to a load that regenerates. Only loss (gate R, the feed's R)
  raises μ. The two resonances decide where that loss has to work.
- **G2 moves the input resonance**: the gate's capacitance, the G2 wires and the input capacitor in a loop. With 20 to 27 pF against a 24 mm gate, 0.76 nH puts it under the band, where μ in band falls to
  0.3; 0.05 nH puts it at 5.7 GHz with 18 dB available; 0.4 to 0.5 nH with enough gate R holds μ above 1 in band with 23 dB. The tuned design has 0.40 nH and 21 pF.
- **The coupling that decides stability is G1's.** With the wires from the gate lead to the input capacitor uncoupled from the drain's, μ at the board's connectors stayed above 1 from 10 MHz to 6 GHz at
  the same gain; with them coupled it fell to −0.7 at 2.4 and 2.6 GHz, and |S22| reached 1.4. No match undoes it, and gate R alone costs dB for tenths. Uncoupling G2 instead made it worse: its part of the
  feedback opposes G1's. Moving the input capacitor 1 mm toward the gate lead, with G1 0.17 mm and D1 0.33 mm over the leads and 0.85 Ω in a 24 mm gate, gave a least μ of about 0.5, and no gain at either port for
  a 2:1 source or a 3:1 load, at the same 15 dB. `gateLoop` and `drainLoop` are the two heights.
- **Run DPD needs hours, and an action had ten minutes.** The manifest now sets `timeouts.action` to eight; without it the host stops the envelope with a message that reads like a failure to converge.
- **μ below 1 is not oscillation.** It says one port can reflect more than it gets for some passive termination of the other. The loop closes only when that times the first port's own termination reaches 1.
  `TuneStep.Withstands` searches both terminations together and gives the VSWR both ports can see at once; a board with a least μ of −0.14 at 2.96 GHz still stood 6:1 on both. The report states that number beside μ.
- **μ at the package leads does not show it.** The combiner is a near short to the main path at 2.4 GHz when the peaking device is off. Judge the board, by the worst reflection for the mismatch it will meet.
- **Lowering the output resonance to 1.9 GHz cost 15 points of efficiency and 2 dB of peak power.** D2 grew by moving its capacitor out, and D1, which spans it, grew from 0.86 to 1.08 nH.
- **Left to choose freely, a search on μ alone took a 3.6 pF input capacitor**, a sixth of the gate's own, and lost 1 to 2 dB of gain with it. Tune keeps to 20 to 35 pF for the main and 30 to 50 pF for the peaking device (less for a small gate) and
  weighs gain against μ.
- **The G2 inductance and the output resonance a user typed were not used.** The first was worked out from the match whatever was typed, giving 2 mm loops across a 0.6 mm gap; the second
  stopped at the resonance Optimize would have picked.
- **The designed wire was not the drawn wire**: a three-point loop against the layout's seven-point arch, 10 to 20 % apart in inductance. Both are `BondLoop.Arch` now.
- **Tune laid its drive out for 9 dB of gain.** With 16 dB the top of the sweep was 7 dB past the peak, where harmonic balance spent minutes a point, and the tuning ran out of time. It measures the
  gain with little drive first.
- **Design board swept 3.5 dB past the tuned drive**, which is 6 dB into compression already, and lost its ten minutes to points that did not converge. It stops at 1.05 of a tuned drive and passes over a point
  that fails. Two causes. The die model's gate diode ran
  exponentially to 60 A/mm; linear from 0.06 A/mm it no longer throws the solver off. And 10 Ω in the gate feed: the gate's rectified current dragged the main bias from −3.4 V to −5.1 V, with a fold in the drive-up at
  0.61 of full drive where no solution follows from the one before. At 2 Ω there is none.
- **One wrong peaking phase took five times as long as a right one**, and an `if` in a die model's equation four times: such an equation is walked as a tree at every sample instead of run as a program.
  A softplus written with `min` and `max` gives the same numbers.
- **Tune weighed efficiency alone, and biased the peaking device 0.4 to 1.5 V too far off.** On one design, −6.4 V against −5.4 V was a point of efficiency for 2 dB of gain at the average. It holds a stated gain now
  (`tuneGain`).
- **A sweep point that does not converge failed the whole tuning**, at a phase it would never have chosen. `simulate` takes `partial`, and such a point is passed over.

## Baseband impedance in the design review (2026-12-27)

- **What a die sees round DC is read four ways** (`BasebandBench`): from its pads with the transistors out, the same with them in, voltage over current of two tones at their
  difference frequency, and the same ratio from the DPD's envelope run where one was made. The circuit outside the dies is linear, so the two-tone voltages equal the
  transistors-out impedance matrix times the two-tone currents, to 1e-9 on the placed board.
- **A voltage over a current is only an impedance where the die's own current makes the voltage.** The peaking gate draws under 1 mA round DC at average power and read 9 Ω
  at 25 MHz where the network is 2.7 Ω: the rest came from the other die. The report takes the ratio at the drains only, and leaves such points out there. The drive is not what
  spoils it: the source has nothing at the difference frequency.
- **A probe at the lead is not the die.** The bond wires are between: 39 Ω at 221 MHz at the main gate lead, 53 Ω at 266 MHz at the die.
- **A netlist copied out of its workspace runs on the default board**, with a note a line and no error: 0.2 dB of gain where the amplifier has 12.

## Packaged design with the nonlinear model (2026-12-27)

- **The first 2.54 mm of each output line was counted twice**, once on the product's board and once in the output network: about 130 W where the bare amplifier made 700 W.
  `PackagedPaths.OnProduct` shortens the network's first line by what the product holds, and that length is drawn as wide as the line is.
- **The series and shunt wires of one device couple**, about 0.1 nH, and the output network took them as separate. `OutputPath.WireM` carries the measured mutual.
- **The packaged dies are the composed model when one is chosen**, held at a stated temperature in the benches: self-heating in a CW drive-up at full drive halves the peak
  power, which a modulated signal's short peaks do not do.
- **Level 1 does not find the input of a real device.** Its phase was tens of degrees from the harmonic-balance optimum and it asked for a 7:1 split. Tune on model sizes the
  capacitors in the package for the input resonance, matches both gates and picks the peaking phase and bias in harmonic balance, for a stated split.
- **An input resonance can be damped away.** Added gate resistance that steadies the device flattens the peak of Re Zin at the package. Tune says which resonances it reached.
- **A tuning is keyed on the design**, and on the model's file name, not its path: with the path, the same document in another folder was placed with the level-1 input.
  Place warns when a tuning is out of date.

- **A choke in the gate feed oscillates with the shunt capacitor.** 22 nH against the input match gave |S11| above 1 at 100 to 200 MHz. The feed is a quarter-wave line with a
  capacitor that is resonant in band, then a series resistor. 2 Ω is enough; each ohm costs about 0.2 dB of peak power through the gate current, so 10 Ω is far too much.
- **The feed is part of the input match.** Changing it moved the response by about 60 MHz and cost 2 dB until Design board was run again. The board's trim is keyed on it.
- **The scoreboard graded the evaluator's estimate** after the model had been run on the board: 41 % against 60 %. It takes the board's result now while the design is the one the
  board was trimmed for. That result is simulated once more in fine drive steps: the trials' coarse ones miss the efficiency's peak and read 5 points low.
- **Efficiency at the average power and efficiency over the signal are two numbers**, about 5 points apart here. The report gives both.

- **Board pieces rounded each for itself did not meet.** Runs and miters left 50 nm slivers (four DRC errors) and one open crack. Everything stands on whole micrometres now and
  widths are an even number of them, each corner rounded once (`Board.cs`, `Grid`, `Even`).
- **The gate short capacitor overlapped the damping resistor** by 25 µm. It stands 0.9 mm past the end of the line.

- **The report's wire lengths were the planned ones** (191 mil against 134 mil drawn). The lengths come from the placed layout only, on the wire bond table.
- **Wire groups are named by `PackagedPlacement.WireGroup`** (MG1, PD2). A design placed before has the old names until it is placed again.

Open:

- A bias lead always gets two wires, whatever its current.
- Tune simulates the wires' planned shapes. The drawn ones differ a little: a tall shunt loop is 0.80 nH drawn and 0.92 nH planned.
- The product's 3D view has no ground under the board lines.
- With the board's gate feed, μ at the connectors is 0.97 to 1 from 2.58 to 3.10 GHz.
- Gain at peak power is about half, in dB, of the gain at the average.

## Leads, bond pads and the input match in the package (2026-12-22)

- **The peaking bias wires crossed the die** in a package with three drain leads: the peaking device took D2, the middle one, and its baseband part always stood toward the package's
  middle or a fixed side, never toward the bias lead it feeds. The devices now take the outermost drain leads (`PackagedPlacement.DrainLeads`, which the die plan, the wire simulation and
  Place all ask), each has its own bias lead, and the baseband part stands on that lead's side.
- **The baseband part has two pins, C and V**, joined by `Rjoin` (0): the bias current reaches the drain through it, so any resistance there is in the supply.
- **An input match in the package is sized to its gate wires, not beside them.** The gate is a fraction of an ohm behind a few ohms of capacitive reactance, so the wires must pass resonance
  before a shunt C raises anything: below it the match wants no capacitor at all. Simulate wires sizes their loops to the wanted L and the capacitors follow the L reached.
- **Known limit:** the output search may pick wires no package can hold (0.05 nH series and over 3 nH shunt for a design in a TO-248), and the packaged amplifier then makes almost no power.
  The Designer says so after Design input; it was so before this change.

## Placed drawings, benches and the packaged product (2026-12-22)

- **A placed design could have two sources at its gates with a splitter chosen**: the splitter exists only once the input is designed, and Place did not design it. Place and Run do now.
- **Efficiency against output power drew five fixed frequencies of the band** and never the Frequency slider's.
- **What limits the packaged example is the wires, not the search.** The network asks for shunt inductances several times larger than a short wire to a capacitor beside the die gives, so
  the drain is nearly shorted. Fewer or longer shunt wires, or the capacitor further away, bring it back.
- **Lines on the board are as wide as the lead's land**, which is the lead and its solder allowance.

## DOH-2 — the evaluator library (2026-12-17)

**Which peaking law each of the note's numbers used.** §5.3, §6.3 and §6.6 were computed with the peaking current linear
from turn-on and a DC current of 2/π of it (`ConductionLaw.Linear`). §9.2 and §11.3 used the conduction-angle law
(`ConductionLaw.ClassC`). At the break point the two agree; between it and full drive the class-C device draws less DC, so
an average efficiency differs by a point or so. A gate that reproduces a note value must use that value's law.

**A quarter-wave line at its own frequency has D = 0**, so the textbook node solve (dividing by each path's D) only works
because cos(π/2) is not exactly zero in floating point. `StarNetwork` solves the node voltage, each path's current into the
node and the termination voltage as one linear system instead, which has no such division.

**The swing limit (D-6)** reduces each current to the largest value, at or below what the drive asks for, that keeps its
own drain within its limit given the other currents, damped by half and repeated until nothing moves. It is only entered
when a drain would pass its limit, so a point inside the limits is exactly the linear solve. In §9.2's amplifier it acts at
about half of a 21 × 50 grid, mostly above the break point off centre.

**§6.6's "equal currents, 0.50 Ropt, constant" row is the best of four realisations**: the two phase branches, each with
the peaking line alone or followed by two quarter-wave lines. Taken alone, the first branch with the line alone gives
56 / 41 / 47 % for B3 + B1, B3 + B1 + B7 and low band; the table's 56 / 47 / 48 % takes the best of the four in each
column. The other rows are one realisation each.

**Headroom is flagged against D-5's peak tolerance (1 dB by default)**, not against 0 dB: a lossless design reads a few
hundredths of a dB short of the specified peak at band centre, and a 0 dB flag would mark every point. In §9.2's
amplifier it marks 1805 MHz (−1.5 dB) and 2690 MHz (−2.8 dB).

**The HB cross-check's devices** are SDD current sources gm·softplus(vg/s)·tanh(vd/k). With k = 0.5 V, HB is 2.4 points
below the evaluator at band centre (76.1 % against 78.5 %); with k = 0.05 V it is 0.3 points below. The knee is the
difference. Each HB solve prints the lossless quarter-wave line's DC warning to stderr; it is harmless.

## DOH-4 — target and architecture (2026-12-18)

**The note's §9.2 table was centred at 2.2 GHz.** The midpoint of B3 + B1 + B7 (2247.5 MHz) gives 406 / 560 / 631 / 560 /
406 W; 2.2 GHz gives the table's 443 / 582 / 627 / 529 / 333 W exactly. Reproducing it needs the centre typed.

**The 0.78 dB class-C step (main at P3dB, peaking not compressed) is not reproduced** by current clipping alone: 0.72 dB
holding the peaking device's drive, 0.98 dB holding its current ratio. The other four cases match, so the tool offers only
"neither" and "both at 3 dB".

**The die plan's one-die-per-device table needs dies above 50 mm**, which the note's own text says are not proposed. The
cap is a parameter, default 50 mm; lifting it reproduces 7 / 6 / 6 sizes.

**A `JsonNode` has one parent.** `a["x"] = a["y"] = node` throws when the second assignment re-parents the node; the
plugin's first reply was an error and the panel stayed empty. Give each key its own value.


## DOH-5 — devices, segments and the odd mode (2026-12-18)

**The joint solve is a fixed point on each device's describing-function conductance.** For given h the gate and drain
voltages are one linear solve (gate rows with the source, Cgs and Cgd; drain rows with the network); h then follows the
gate swing it produced, damped by half. The swing limit lowers h by limit/|vd| until the drain is inside it. On §8.8's
deck this reproduces HB's 346 and 187 W to 0.1 W, so the Miller detuning of the input is the whole effect there.

**Two operating states with a resonant input.** With the input conjugately matched at the break point (§8.8 deck, Cgd
0.04 pF/mm), above drive 0.9 the limited iteration settles where the peaking device is off and its gate network, seen
through Cgd, shorts the node: output 0 W while the unlimited solution delivers 390 to 516 W. Not resolved; DOH-11's input
design must check it against HB.

**The odd mode is set by the gate loss.** §7.5's frequencies come out of the half circuit with no input resistance; 0.5 Ω
per 25 mm stops two of its five cases growing, and §7.6's HB onset (between drives 1.2 and 1.3) needs about 0.08 Ω. A gate
bridge is therefore proposed both with the device's Rin and with none.

**A half circuit with no loss is exactly on the axis** when gm is zero; its roots come back with ζ of order 1e-9 of either
sign. `ModeResult.Grows` reads ζ < −1e-6 as growth, so an off device is not reported as oscillating.

**Scaling a row of the determinant by a resistance that may be zero loses the row.** The first odd-mode polynomial
multiplied the gate-pad row by Rin; with Rin = 0 the bridge resistor dropped out of the determinant. The gate is now one
node seen through Rin + (Lg ∥ R/2), multiplied by that branch's denominator.

**One line completes an inverter only for some insides.** Inside + line is a pure inverter at the centre when
Z0² = D·b/(A·c) (A, D real; B = jb, C = jc) is positive; a lone shunt Cds has b = 0 and no line completes it. The
friendly report says so rather than giving 0 %.

## DOH-6 — level-2 laws extracted from HB (2026-12-18)

- **A Y-matrix linear in vd, fitted by least squares over the loads, got worse as loads were added** (−1.5 dB, −6.9° at high drive
  with a 30° load in the set). The laws are now tables: at each gate swing, Id = G21(a, |vd|)·vg + Y22·vd and Ig = G11(a, |vd|)·vg +
  Y12·vd, one column per extraction load, read by the drain swing that load made. The drain-swing dependence carries the load.
- **The peaking device's off-state loading needs its own bench.** While it is off its drain swings far past anything its own drive
  sweeps reach, so Y12/Y22 come from a bench with the gate at bias and the drain driven, as a table against |vd|. Back-off errors
  fell to ~0.1 dB / 0.5° with it.
- **The harmonic terminations must match the benches.** The benches short the gate and drain harmonics; a comparison circuit that
  left the gate harmonics open showed a systematic back-off phase offset.
- **The drain swing a load makes is found by bisection**, not a damped iteration: in the knee the iteration oscillated (12.5° on a
  held-out load). The joint evaluator halves its step whenever a step grows, and warm starts each drive from the one below.
- **Points past the extracted drain swing are NaN, not drawn**: above the table the laws are extrapolation, and on one design the
  joint solve settled there on a wrong branch.

## DOH-6b — the extraction covers the design's swings; level 2 without the swing limit (2026-12-18)

- **An extraction load at the pins is not the load the generator sees.** The design absorbs the drain capacitance in its
  first shunt inductance, so its main sees 2.5·Ropt at the generator at back-off; a bench with 2.5·Ropt at the pins showed
  the generator 0.8 of that at −38°. Level 2 on the default design then asked for drain swings past every sweep (55-58 V
  against 50.7 V) from drive 0.3 at the low band edge. Each load bench now resonates the drain capacitance the drain-driven
  bench measured (`Benches.Sweep(absorbF)`, `Level2Laws.AbsorbedF`); `Level2Laws.AtPins` turns a generator load back into
  the pin load `CurrentInto` takes. A load at twice the back-off load is added, so the table holds the knee.
- **Many "uncovered" points were not past the table at all: the damped fixed point had not settled.** With its step only
  ever shortened it stalled at the knee. Newton on the gate and drain swings, with a halving line search and the damped
  iteration behind it, settles them: frequencies with a dropped point went from 21 of 41 to 11 (all at the low band edge,
  genuinely past the table), and to none with the loads at the generator.
- **10 drives leave the knee between two rows** of the gate-swing table: −0.35 dB at 16 Ω × 0.5 against HB. 14 drives:
  −0.11 dB. The plugin's default is 14.
- **The level-1 swing limit is not applied to level 2.** The laws fall with the drain swing already; on top of them the
  limit picked a wrong branch above drive 0.9.
- **The level-1 → level-2 conversion keeps Ropt at the pins.** Reading it at the generator (`AtPins(ropt)`, generator current
  |vd|/Ropt) moved the input match so the joint solve found the peaking device on at back-off (129 W at drive 0.2, 1805 MHz)
  and dropped drives at the low band edge; at the pins every drive is drawn. Open, not understood.

## DOH-10 — the output network (2026-12-18)

- **The note's §8.7 baseband numbers put the bias lines and the drain feed at the drain**, in parallel with Cds, except the two
  "no shunt wires, baseband network off" rows (761 and 987 MHz), which only come out with the feeds behind the series wires and
  the lead (0.17 nH on the 25 mm main). `Baseband.At` puts the feeds at the lead by default, where they are; with
  `feedsAtLead: false` every shunt-wire row of §8.7's four baseband tables comes back to the digit. At the lead the
  shunt-wire rows read 2 to 7 % lower in frequency (212 → 206 MHz below 1 Ω, 74 → 69 MHz with no 10 nF at 90°).
- **Shunt wires are retuned with the decoupling branch in series with Cshunt**, not Cshunt alone: the 0.96 nH of the 50 pF
  row needs the 10 nF branch's inductive 2.8 Ω at 1.98 GHz; Cshunt alone gives 0.87 nH. `OutputPath.ResonantShuntL` does
  this; the "no baseband network" column is retuned without it (394 MHz, not 389).
- **The search reproduces the note's decks**: the same element order (Cds, shunt wires to Cshunt, series wires and lead,
  bias lines, then lines with Q 150 and inductors with Q 100), the same variable ranges and the same merit. The differential
  evolution updates members within a generation rather than after it; that changed no table by more than the spread of starts.
- **The §8.7 and §8.10 shunt-wire columns are referred to Cds alone** (the decks' ratio), while the panel's shunt-wire value is
  referred to Cds with Cshunt and the baseband network in series (`PathTemplate.ShuntReferenceWithBlock`), the value shown on
  screen as "resonant".
- **An in-process `JsonObject` holding an `int` is read as absent by the temperature host call**: `count = 12` (an int
  `JsonValue`) failed `TryGetValue<double>` and the array was solved as one wire, a runaway; `startC = 150` was refused. Over the
  plugin wire the numbers are parsed and nothing is lost. Callers in process write doubles.
- **The instant evaluator is fundamental-only**, so phase 4 shows the second and third harmonic impedance at each generator from
  the network, and no cost; §8.4's cost needs HB (phase 5).

## DOH-10b — package host call, harmonics rule, wires made physical (2026-12-18)

- **The int-as-absent defect was the host side's**: `TryGetValue<double>` on a `JsonValue` built from an `int` fails, so an
  in-process call read `count = 12` as absent (one wire, a runaway). Every number a host call reads now goes through
  `PluginValueFormat.TryNumber`, which takes any JSON number kind (`temperature`, `lineModel`, `package`).
- **A host call cannot carry a key named `type`**: the plugin frame merges the call into the `host` envelope, whose `type` is
  `host`, so `package` takes the package type as `name` and replies with `name`. The first spelling came back as
  "'host' is no package type".
- **The plugin's copied lead values matched the component** (CER-780S-4 0.341 nH against 0.289/0.85 = 0.340); they are gone, and
  the plugin reads D1 (main) and D2 (peaking) from the `package` call, with `solved` saying where a lead is the estimate alone.
- **The drain-harmonic table prices Cds alone at about 9 points**: 0.35 pF/mm at 80 Ω·mm is 1.4 Ropt at 2f₀. A note on that
  would fire on every design, so phase 4 notes only what the network adds to Cds alone (`DrainHarmonics.CostOverCds`).
- **Make physical sizes each array's loop height to the network's inductance** by a secant on the coupled wBond solve (loop 0.1 to
  2 mm); an array that cannot reach it says which way to go. On the default design the quick start's series value (0.05 nH) and
  the shunt values (0.88/2.12 nH with 6/8 wires to a Cshunt next to the die) are not reachable: the physical row of the ledger
  reads 34.8 % against 48.9 %. That is the finding Make physical exists for, not a defect.

## DOH-11 — the input network (2026-12-18)

- **The break-point collapse was the swing limit, not the input.** Lowering each generator's h until its drain sat at the
  limit is a fixed point with two answers when the peaking gate is resonant with its drain through Cgd; above drive 0.9 it
  landed on the one with the peaking device off (0 W). The level-1 knee is now the describing function of
  gm·max(0, vg(t) − Vt)·tanh((vd(t) − Knee + κ)/κ), κ = min(Knee, 0.5 V) — HB's tanh(vd/0.5 V) exactly for §8.8's devices —
  solved by Newton on the gate and drain phasors (difference Jacobian, halving line search) and continued from the drive
  below; the old limit stays as the fallback when Newton does not settle. The closed-form conduction-angle current is kept
  and only the knee's correction is integrated (512 points), and only once a drain comes within 12 κ of its edge.
- **It also moved the level-1 numbers to HB's.** §8.8, no Cgd: 609.4 W / 76.1 % (HB 609.27 / 76.1; the old limit gave
  615.3 / 76.6). The note's two redesigned inputs: 607.5 W / 77.0 %, AM-AM 2.00 dB, AM-PM 44.3° (HB 603.7 / 77.0 / 1.98 /
  44.3) and 644.1 / 75.9 / 2.02 / 9.96° (HB 649.4 / 75.9 / 2.00 / 10.0); with the old limit they were 531.6 W and 0 W. The
  break-point match: 397.6 W / 47.5 % (HB 399.6 / 47.5). Cost: 10 ms for 50 drives at one frequency when the knee acts.
- **The evaluator's own input search lands near the note's, and HB agrees with it.** Nelder-Mead on six values (each match's
  reactance, the drive, the split, the phase offset, the peaking bias; scales in log) with §8.8's merit: 630.7 W / 76.9 % /
  AM-PM 36° for efficiency (HB on that design 629.5 / 76.8 / 36.3), 631.3 / 75.8 / 9.9° with AM-PM held to 10° (HB 636.9 /
  75.8 / 10.0). Left free on a phase-4 design it drove the gates 20 dB harder to buy a few points, so the search is held to
  10 dB of extra drive (assumed; §8.8 needs 9).
- **Two drives is the back-off efficiency with the peaking current's amplitude and phase free.** For each ratio and phase
  the main current that gives the back-off power follows exactly (P ∝ I²), so only a 2-D scan is needed; capping the
  currents at the design's peak currents cost 1-1.5 points against §8.1's table, swing-limited only reproduces it to 0.5.
- **The gate's second harmonic is a quadrature term of the same describing function.** gm-only level-1 devices, 0.5 V knee,
  the drains shorted: §8.4's gate table to 0.2 points and 0.1 dB, best phase 0°, worst 180° (relative to twice the
  fundamental's phase).
- **An unused node of a nodal circuit makes its matrix singular.** The splitter's six-node circuit leaves one node idle for the
  coupler; a row with no entries gets a 1 on its diagonal.

## DOH-12 — Place and Update Schematic

- `Placement.Cells` writes level-1 cells whose HB matches the evaluator to 0.42 % / 0.25 pt over a band map. Every ideal helper
  part (DC blocks, chokes) must be negligible against the 30 mΩ drain tank or the sub-ohm gate source: a 1 µF block detuned the
  tank (+7 % power), so blocks are a millionth (drain) or a ten-thousandth (gate) of the reactance beside them.
- Parallel dies each with an inductor from VDD to one drain net are a loop of shorts at DC (singular MNA): the feed is a choke
  with 1 mΩ in series, and the harmonic tank's inductor goes to ground through a block.
- A value written into an expression must be parenthesised: `2*pi*f*Lser+Llead/100` was 1.45 Ω in series (−42 % power).
- Placed blocks name their values as VAR rows, so Update Schematic (the `cell` host call) changes values without redrawing.
- DOH-12b: parallel dies joined to one drain net by nothing but WSProbes make the envelope's port impedance matrix singular
  (identical rows); 10 µΩ between each die and its probe fixes it (1 mΩ already moved the HB gate by 0.03 %).
- DOH-12b: NDF cannot passivate a level-1 die inside the amplifier: `PassiveParams` refuses a sub-cell path and a global
  passed through the hierarchy reads as "no device reads it". The stability bench runs without NDF.
- DOH-12b: through the splitter, a lossless quarter-wave transformer from 50 Ω to a sub-ohm gate source resistance is far too
  narrow (45 % power error at the band edge); the placed splitter uses an ideal transformer, assumed.
- DOH-12b: two dies per device on one pair of nets with one wire array across both fail LVS; each die has its own nets and
  arrays, and wedge feet sit 50 µm in from the die edge so they do not overhang the pads.

## DOH-12c — the gates load the splitter

- The 3.7-18.5 % gap between HB and the evaluator through the splitter was the gates' loading: off centre the splitter's
  outputs are neither matched nor isolated, and the gate networks reflect. `DohertyProblem.SourceReflection` (each port
  referred to its source resistance, so the ideal transformers carry it unchanged) and `InputSource.At` (the Thevenin
  source at the intrinsic gates as a matrix) close it to 0.30 %; leaving it out reproduces the old table to the digit.
- The drive law's lag must be applied to each source wave before the coupling mixes them, so `T` acts on
  EMF·feed·lag, not on the Thevenin voltages.
- The map bench sweeps split and phase, which a passive splitter fixes, so it drives the gates from two sources; with a
  splitter the gates' side is its own cell (`{name}_core`) and the amplifier is the splitter plus that cell.
- The packaged product wired into an amplifier delivers about 0 W: the input match was designed to the bare gate, and the
  gate lead, wires and 44 mil board line in front of a sub-ohm gate leave 0.26 V at the die for 1.57 V at the pin.

## DOH-13 — the packaged gate, and the driver

- **The packaged amplifier's ~0 W had three causes, not one.** (1) The input match was made to the bare gate: Design input
  with a package now runs circuitRF's S-parameters of the product with its dies taken out (`PackagedPlacement.PathBench`, a
  port on each pin and pad), reduces them to each device's gate path and drain path (`PackagedPaths`, the pads of a device's
  dies joined, every other port shorted) and matches at the product's input pin through them. (2) The product's dies had no
  Cds: the output design keeps Cds in its network, the bare amplifier's output block carries it, the product carried nothing;
  the die now does. (3) The dies inside the product took no F, so their 30 mΩ harmonic tank sat at the centre and **shorted
  the drain 9 % below it** (0.007 W at 1805 MHz against 25 W at the centre); F now passes through the product.
- **The phase-4 wires are not physical in the shipped 4-lead package**: with the default counts Make physical reaches 0.50
  and 0.37 nH of shunt wire at a 2 mm loop against 1.71 and 4.31 nH wanted, and 0.31/0.23 nH of series wire at 0.1 mm
  against 0.12/0.08 nH. Placed with 0.3 mm loops the drain pad saw j0.23 Ω at 2 GHz (a short). Packaged Place now draws the
  wires at Make physical's loop heights when it has run.
- **A chain per path cannot hold the package's gate-to-drain coupling.** The product's Z between a die's gate pad and drain
  pad is about j0.08 Ω at 2 GHz against the drain pad's own j1.2 Ω; with amperes at the drain that is volts at a 3 V gate.
  HB and the evaluator's packaged model agree at saturation (peak within 3 %) and part by up to 2× in linear gain.

## DOH-13 — the driver stage and a Doherty driver by reference

- **Driver contours at fixed full drive are not a driver's.** With the level-1 current unlimited and a soft knee, the
  efficiency at the rated gate swing keeps rising into the knee as the load goes up (max η near 6× Ropt). The contours are
  read at 1 dB gain compression or the rated swing, whichever comes first (`DriverStage.At`).
- **Match the driver's input with Cgd in.** Matched to Rin and Cgs alone (`Level1.MatchedInput`), the Miller capacitance
  detunes the gate at every load above a few ohms and the "load" contours are the input's mismatch. `MatchInput` matches it
  at full drive into Ropt (`InputMatching.Match`, available power kept).
- **The contours referred to Ropt do not change with the driver's width** (every value is per mm), so one rescale sizes the
  driver exactly (`DriverContours.Scaled`).
- **The Doherty's input at the splitter is |Γ| ≈ 0.65 at peak** on the default design: the peaking gate's Miller
  capacitance moves with its conduction. An L-section designed at the centre leaves the band's ends far from the driver's
  load and the driver limits there. The lineup reads the final stage by delivered power, (1 − |Γin|²)·available, which sets
  its state whatever the source; so the lineup's AM-AM is not the sum of the two stages' transducer-gain AM-AMs.
- **A quantity sent as a bare string ("0 dB") is read as absent** by the plugin's `Inputs.Q`: circuitRF sends quantities
  as `{value}` objects; a hand-driven harness must send a number.
- The placed lineup's driver plane (an IProbe after the absorbing inductance) matched the evaluator's moving load to VSWR
  1.0009 at three drives; the placed interstage is lossless, so the evaluator's 0.5 dB loss must be zero to compare.

## DOH-13 — the lineup on Run, the Chain Budget block, quantity strings

- **The lineup bench must not sweep the driver to its rated gate swing.** That is about 2.7× the Doherty's full drive on
  the default design; HB did not converge there and the simulate call failed the whole run. `PlacedDriver.TopDrive` (the
  most the driver gives at the Doherty's full drive, plus 10 %, over the frequencies where it does not limit) is the
  sweep's top; a limiting band edge reads drive 1 and must not set it.
- **A quantity string is now read or refused** by the plugin's `Inputs.Q` (number, optional SI prefix, one of circuitRF's
  units); the earlier note above, that "0 dB" reads as absent, no longer holds.
- **The Chain Budget block** (`ChainBlock.From`): the lineup's AM-AM at the centre as `Model=Table`, Pdc at the average
  output. The chain's Pout column is the input plus the small-signal gain, as for any stage, not the table at that input.

## DOH-14 — the three-way tapped line

- **A tapped line is not a star**: the first peaking device joins the main's path partway, so `TappedLineNetwork` solves tap
  voltages, path currents, trunk currents and the termination voltage as one system (no division by a quarter-wave D).
- **The main saturates at drive I1·ΣI/(I1 + I2)²** (0.665 for 21 + 39 + 54). Each peaking device on its own conduction law
  cannot follow the ideal current, which kinks when the second turns on; the best average at the centre comes with both
  turning on late (0.900, 0.925) and the swing limit holding the main in between, at 8.2 dB of gain spread. No turn-on pair
  reaches the study's 3 dB.
- A three-way's phases 3 to 5 run on its two-way twin (`Designer.Compute`), said on screen, until they take three devices.

## DOH-15 — linearized efficiency, and what the modulated benches got wrong

- **L2 is the clipping table, not a second model.** A perfect memoryless inverse leaves only clipping at the actual peak, and
  §5.1's table already says what clipping costs in ACLR and EVM; `PeakAllowance.Quality` interpolates it (and extends its
  last step past 1.5 dB, marked "≈" on screen).
- **The supply decoupling was grounded.** The device cell's CTB went from the drain feed to ground with a 10 µH choke in
  series, a loop of about 10 ms; an envelope record is under 1 ms, so the supply current stayed at its first HB value and
  the drain efficiency read 24.6 % where it was 29.8 %. CTB now sits from the feed to VDD: identical in HB, where VDD is AC
  ground, and the die's baseband current flows in the supply in envelope.
- **The 30 mΩ second-harmonic tank is a 6 MHz filter.** At the die's load its bandwidth at F is a few MHz, so a 20 MHz
  carrier's edges saw 11 dB less gain than its centre in CW envelope. The modulated benches (env, dpd) replace it with a 1 Ω
  tank (±0.6 dB over ±8 MHz, HB moved by about 1 %); the placed cell keeps 30 mΩ. A tuner short was flat but its envelope
  supply power disagreed with HB by 15 %. DOH-12b's modulated numbers carried both faults.
- **DPD cost is the warm-up, not the record.** An NR carrier's record is one 0.5 ms slot whatever Record says. With
  Warmup=auto the envelope split into segments warms each up for five of the circuit's slowest time constants (the bias
  choke), and one run did not finish in 15 minutes; Warmup=5e-6 stated with Segments=auto, at 122.88 MS/s, runs no DPD and
  one DPD iteration in 266 s.
- NMSE and AM-AM from the envelope are not trustworthy on this design (NMSE +0.4 dB with ACPR at −100 dBc in a linear run);
  ACLR from the PSD is. The step reads ACLR, EVM and DE only.


## DOH-16 — what building the packaged example found

- **Staged runs took no board (fixed in part b).** Design input's path bench and Run's Packaged bench are `.cnl` files in
  the plugin's staging folder, outside the workspace; `simulate` passed `--workspace`, but a netlist outside a workspace
  binds no technology, so the product's MLIN board lines took the 1.6 mm, εr 4.4 default while the placed cells took the
  workspace's board. On B3 + B1 in CER-780S-4-2 (wires 32/2/40/2) the same netlist read 28.5 / 29.4 / 25.8 / 24.0 / 23.0 W
  staged and 10.0 / 2.3 / 38.5 / 42.8 / 39.8 W in the workspace, 1805 to 2170 MHz. Now `PluginHostServices.Simulate`
  writes the session workspace's default technology into a staged netlist that names none (see `src/Design/RESOLVED.md`).
  Re-made, the packaged example's Design input reads peak 30 W (22 W before), and the Packaged Run's HB at full drive,
  176 / 91 / 12 / 44 / 37 W, is close to the placed drawing's 136 / 91 / 5.9 / 45 / 38 W; what is left is the drawn wires
  against the plugin's own (the drawn product's wires, below).
- **Wires spread to the die's edge.** `PlacePackaged.PerDie` spreads a die's wires over the whole die width; the pad stops
  50 µm short (`DieClay`), so past about 12 wires per 12.6 mm main die the outermost feet land off the pad and LVS reports
  them. Make physical spreads them the same way and does not warn. Spreading over the pad (die width less twice the pad's
  edge inset) in both would fix it.
- **The drawn product's wires are the layout's**, re-seated by `derive`, not the 4-point wires the plugin wrote; HB of the
  drawn bench and of the kept `.cnl` differ (24.75 against 38.5 W at the centre on the case above).

## DOH-16 part b — the MMIC example

- **Build is read and never used.** `Inputs.Build` is parsed from the `build` parameter, but nothing in the plugin reads
  it (`Chain.DefaultOutput`, which would lock segments per build, is not called). n78 / 5 W / 28 V GaN gave identical
  output with Build *MMIC* and *Package and board*. The MMIC example sets the Chain table's four rows absent instead.
- **No die layout without a package.** Place writes layout only for the packaged product (`PlacePackaged`); a design
  with no package is placed as schematics of ideal lines and lumped parts, whatever the Build.

## DOH-16 part b — the module example

- **A leadless package has no D1 lead.** `Networks.Ask` takes the drain leads by name (D1 main, D2 peaking); the leadless
  bodies (`PackageBodies`, from `SmtPackageTable`'s no-lead rows) name their pads 1..n, so naming one gives "no D1 lead"
  and nothing packaged is placed (roles since: see the form factor section below). Mapping a leadless part's pads to the two drains (and gates, and video) is a
  convention the package table does not carry yet. The module example uses the pad's inductance as each path's Lead.
- **The lineup bench is harder to converge than the Doherty's.** B41, 8 W, 28 V GaN with driver: 2 of 100 lineup
  points (vn 0.24 at 2544.5 and 2593 MHz) stop at 100 iterations, ‖F‖ about 2e-3 to 4e-3; the Doherty's own drive-up
  converges everywhere.

## Form factor, leadless packages and laminate modules

- **A form factor sets only what is still at a new design's value.** `FormFactor.Settings` keeps that value beside each family's; the test holds it to the manifest's
  defaults, because a default changed in one place would make every pick overwrite the designer or skip the setting.
- **A leadless package's pads get roles** (`PackageRoles`): one side inputs, the other outputs, planned a quarter turn round so that the planner has one frame. The
  layout is turned back by `derive.turn`, which is measured from how the schematic draws the part: a cell placed without its `arrange` turns differently.
- **A die's layers are not the laminate's.** A die has its own technology, and its bond pad (layer 1) read as laminate metal gave a false "copper that no schematic part owns"
  warning. `PlacementOverlaps` leaves chips out now (`ChipCells.IsChip`).
- **The module laminate's bar vias are rectangles on via layers of their own.** `ViaShape` is round only; a rectangle on a via layer is extruded over the span like any other,
  so the 3D view and the thermal solve have them. Stack, pinout and outline are typical values.
- **The lumped splitter is the Wilkinson at its centre only.** C-L-C sections in place of the lines and one matching section per output; a lag near 0 or 180 degrees needs values out of
  range, so the sections' shares are chosen away from there.
- LVS reports opens on the placed board that are not there: a package lead soldered over the 2 mil gap to its line is not counted as joining them, and a part tapped partway along a
  line stands at the line's end in the schematic.

## Temperatures drawn on the wires and the board, and what the report says of its models

- **The wire and trace temperatures were already solved at places along each length and only the hottest was kept.** Harmonic balance now gives the profiles
  (`WireTempAlong`, `TraceTempAlong`), and `render --heat` paints them, so the report's heat maps need no thermal solve.
- **The report names the temperature model on the slides that use it**, wires and traces separately, so a 3D thermal source can replace either without the text lying.
- **DVR is the DPD bench's model.** With the traps on, a Doherty's gain bends where the peaking device turns on; a low-order polynomial left most of it, and straight pieces
  over amplitude zones follow it. A Data file keeps the model it was saved with.
- **Envelope drain efficiency reads above the efficiency weighted from one tone.** Of about 4 points at one design, 2 were the signal (the output's peak to average ratio is less than
  the input's), 1 was the harmonic count (3 against 6), and the rest was not traced. The report says which is which.
- **A Greek Ω lower-cased is ω**: do not lower-case a label that may hold a unit.
