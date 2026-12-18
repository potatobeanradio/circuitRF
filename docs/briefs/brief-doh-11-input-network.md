# DOH-11 — phase 4, input network, solved with the output

**Status: written 2026-12-17, not started.** Series overview: `brief-doh-0-overview.md`. Needs DOH-10.

Read: `docs/design/doherty-designer.md` §6.2 (the phase branch, θPM), §8.1, §8.4 (gate harmonics), §8.8, D-12.

## Why

Feedback capacitance moves the gate's match with drive, by more on a Doherty than on a class-AB amplifier, because the load moves (§8.8).
Without redesigning the input for it, adding 0.04 pF/mm cut peak power from 609 to 187 W in the note's HB check; redesigned, it came
back, at the cost of 4 to 9 dB more drive depending on how hard AM-PM is held. So the input and output are solved together (D-12).

## What to build

**R-doh11-1. The theory of §8.1**: drive-times-size product, peaking current capability, input power ratio and the gain given up in
the split, for the current design. Gate bias with its effect on break-point and average efficiency and on AM-AM.

**R-doh11-2. The splitter** (§8.1): uneven split, type (coupler, or Wilkinson with a delay line), phase offset and delay, fitted across the
band with the remaining error shown, with each device's drive-dependent input impedance as its load, and its isolation in the stability
loop.

**R-doh11-3. The joint solve** (§8.8): the input match designed for the whole load trajectory. The input impedance from break point to
peak on a Smith chart, with the gain and the phase it causes; matching at peak, at the break point or between them is the designer's
visible choice. The resulting phase feeds θPM (§6.2).

**R-doh11-4. Two drives as a benchmark** (§8.1): off by default, one curve marked research, never on the scoreboard.

**R-doh11-5. Checks** (§8.8): drain swing reaching the off-state peaking gate through Cgd, with the gate network as built; the closed loops
Cgd adds, passed to the stability checks of DOH-5.

**R-doh11-6. Envelope-tracking gate bias** as a law, and threshold spread as a sensitivity (§8.1).

**R-doh11-7. Gate harmonics** (§8.4).

## Gate

Checked once, numbers in the findings. **No new permanent test** unless the joint solve breaks silently; DOH-5's Cgd test covers the device.

- §8.8's table in HB and in the evaluator: unchanged inputs 187 W / 38 %; redesigned 603 W / 77 % with AM-PM 44°; with AM-PM held to
  10°, 649 W / 76 %. The evaluator within 5 % of HB on power and 2 points on efficiency.
- §8.1's table of split ratios and gain given up, and its two-drive table.
- §8.4's gate-harmonic table.
