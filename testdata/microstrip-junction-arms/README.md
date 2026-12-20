# Microstrip junction arms

Regression data for brief DFR26-5 (R-dfr26-5-3): `MTEE` and `MCROSS` simulate the arm lengths they draw
(`L1`-`L3`, `L1`-`L4`) as MLIN sections from each pin to the junction's reference plane, with the junction
between them.

`junction-arms.cnl` holds twelve circuits, gated by `tests/Core.Tests/Devices/Microstrip/JunctionArmTests.cs`:

1. A tee with no branch past its through line, pin 3 open, against one MLIN of `L1 + L2`.
2. A tee with a real branch against the same junction built by hand from an `MTEE` with no lengths and three MLINs.
3. A cross whose arms 3 and 4 stop at arms 1/2's edge, pins 3 and 4 open, against one MLIN of `L1 + L2`.
4. A cross with four real arms against its junction built by hand with four MLINs.
5. A tee on a 0.635 mm ceramic substrate against circuitRF's planar EM solver at 5 GHz, to 0.03 in S.
6. A 42 mil line meeting a 500 mil one on 20 mil εr 3.66 board, with its width step, against the planar EM solver at
   2 GHz: 0.028 in S with the step, 0.134 without.
7. The same with `Step=no` on the wide line: no step.
8. A tee arm meeting a line of another width (a step), and three lines on one node (a junction, no step).
9. Two joined lines on different substrates: no step, and a warning naming both.
10. A line between two others of other widths: a step at each end.
11. A 42 mil open stub against the planar EM solver from 0.5 to 2.5 GHz: 0.014 in S11 with its open end, 0.029
    without.
12. Free ends that take no open end: `OpenEnd=no`, and a line end with a capacitor on it.

For the first four the reference is exact, not fitted: two uniform lines of the same width cascaded ARE one line of their summed
length, and a junction behind lines is the hand-built circuit by definition. Agreement is to 1e-9 in S
(50 Ω) from 0.1 to 10 GHz.
