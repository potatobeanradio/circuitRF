# DPD, two carriers over 400 MHz

The GaN amplifier of the *DPD* example driven by two NR 20 MHz carriers at -190 and +190 MHz (400 MHz occupied span) and
linearised by a dual-band DPD (`MultiBand=yes`, K = 13, M = 2): each carrier gets its own predistorter whose terms see both
carriers' envelopes. The envelope engine carries each carrier on its own fundamental (the lattice), which is far faster than one
envelope over the whole span.

    circuitrf dpd DPD_2C400/schematic/DPD_2C400.csch -o DPD_2C400.npy

`DPD_2C400.cdd` shows this bench's result with the layout of the single-carrier display. EVM and the constellations are the whole
signal's: both carriers are demodulated and their symbols drawn together (`EVM_all_pct`, `Const_all`); ACPR is the worst carrier's
and the channel power the total (`ACLR_all`). The same results per carrier are in `EVM_pct`, `Const` and `ACLR`.

ACPR1 goes from about -26.7 dBc to about -79 dBc. The intermodulation products between the carriers (2f1-f2, 2f2-f1, at about
-24 dBc) lie outside both bands and are not corrected, so AM-AM and AM-PM, which are taken on the whole output, stay spread after DPD.
