# LVP-2: a port between two metal levels with a third between them, against 3D

`../level-port` with one more level. The planar run builds a via CHAIN from the port's pad to the other pad, one via
per gap, as the extractor builds a drawn via that spans several levels. No solver runs in CI; `refs/` holds what the
runs wrote. `src/Engine/Mom/RESOLVED.md` §LVP-2 has the write-up.

## The structure

Ground plane, 100 µm of εᵣ 3.0, `M1`, 100 µm of εᵣ 3.0, `M2`, 100 µm of εᵣ 3.0, `M3` (`tech/lvp-4.ctech`). The
lines and pads are `../level-port`'s, with the upper ones moved from `M2` to `M3`. `M2` carries a floating 200 µm
square well away from the port, so it is an analysis level the port's via has to pass through. The via layer spans `M1`
to `M3`.

- `via/` joins the two pads with a 150 µm square via drawn from `M1` to `M3`.
- `gap/` has no via. Port 3 is an internal port at the pads' centre, on `M3`, whose Return is `M1`. In the planar run
  the run builds a 150 µm chain `M1`–`M2`–`M3` with its cross-section on `M2`, and the port is the gap in the `M2`–`M3`
  segment. In 3D it is a vertical lumped sheet 300 µm wide from the `M3` pad down to the `M1` pad.

## The runs

Ports 1 and 2 are wave ports in 3D and de-embedded edge ports in the planar runs. 1, 5 and 10 GHz, Release build.

| File | Setup | Size | Wall |
|---|---|---|---|
| `refs/via-emerge.s2p`, `refs/gap-emerge.s3p` | `*/em/emerge.cem`, EMerge Accurate | 3,555 / 3,509 tetrahedra | 8 / 10 s |
| `refs/via-emerge-fine.s2p`, `refs/gap-emerge-fine.s3p` | `*/em/emerge-fine.cem` | 11,698 / 11,319 tetrahedra | 13 / 24 s |
| `refs/via-planar.s2p` | `via/em/planar.cem` | 3,137 unknowns | 389 s |
| `refs/gap-planar.s3p` | `gap/em/planar.cem` | 4,329 unknowns | 520 s |

The planar runs are ten times `../level-port`'s. The via's cross-section on `M2` is a 150 µm conductor there: it is
the narrowest metal in the setup and the edge mesh grades round it, and every cell it covers carries a vertical unknown
in each segment (122–126 against 8). A drawn via through several levels is meshed the same way.

## What they show

Worst |ΔS| over every entry, and the complex VSWR between the two answers' reflections:

| Pair | 1 GHz | 5 GHz | 10 GHz |
|---|---|---|---|
| EMerge Accurate vs fine, `via` | 0.0030 (S11 1.006) | 0.0135 (1.028) | 0.0236 (1.050) |
| EMerge Accurate vs fine, `gap` | 0.0027 (S33 1.005) | 0.0130 (1.023) | 0.0244 (1.043) |
| **Planar vs EMerge fine, `via`** | 0.0019 (S11 1.004) | 0.0090 (1.019) | 0.0133 (1.028) |
| **Planar vs EMerge fine, `gap`** | 0.0020 (S33 1.003) | 0.0097 (1.016) | 0.0185 (1.042) |
| Planar: `gap` with port 3 shorted vs `via` | < 5e-5 | < 5e-5 | < 5e-5 |
| EMerge fine: `gap` with port 3 shorted vs `via` | 0.0011 (S11 1.002) | 0.0056 (1.010) | 0.0106 (1.019) |

**Closed form at low frequency** (port 3 sees both 50 Ω terminations in series, S33 = 1/3, S31 = −S32 = −2/3). EMerge
fine at 1 GHz: S33 = 0.334 + 0.005j (Z = 100.1 + 1.2j Ω), S31 = −0.664 + 0.046j, S32 = 0.666 − 0.026j. Planar: S33 =
0.334 + 0.004j (Z = 100.2 + 0.9j Ω), the same S31 and S32 to three places. At 10 GHz Z = 108.5 + 10.3j Ω (EMerge
fine) and 110.8 + 6.4j Ω (planar). Planar reciprocal to 7e-9.

**Loaded across port 3**, |S21|, planar / EMerge fine:

| Port 3 load | 1 GHz | 5 GHz | 10 GHz |
|---|---|---|---|
| open | −36.57 / −39.03 dB | −22.43 / −24.92 dB | −15.93 / −18.50 dB |
| 0.5 pF | −10.04 / −10.13 dB | −0.92 / −0.97 dB | −0.05 / −0.06 dB |
| 1 pF | −5.24 / −5.28 dB | −0.17 / −0.18 dB | −0.06 / −0.06 dB |
| short | −0.01 / −0.01 dB | −0.07 / −0.07 dB | −0.24 / −0.24 dB |

With the port open the lines couple more strongly in the planar run: |S21| 0.0148 against 0.0112 at 1 GHz and 0.160
against 0.119 at 10 GHz. In `../level-port` the open row agrees (planar 0.4 dB the lower). The difference here is the
via's piece on `M2`, which conducts to the `M1` pad and sits 105 µm under the `M3` pad; 3D's sheet has nothing there.
That is the likely cause and it has not been isolated.
