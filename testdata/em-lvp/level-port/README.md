# LVP-1: a port between two metal levels, against 3D

A lumped port whose two terminals are metal on two different levels, solved by the planar kernel and in 3D by EMerge,
beside the same structure with a via where the port is. `docs/briefs/brief-lvp-1-port-between-levels.md` is the
brief. No solver runs in CI; `refs/` holds what the runs wrote.

## The structure

Ground plane, 100 µm of εᵣ 3.0, the buried level `M1`, 200 µm of εᵣ 3.0, the top level `M2`
(`tech/lvp-3.ctech`, PSV-3's one-region stack). A 200 µm wide, 1 mm line on `M1` runs into a 300 µm square pad;
the same pad on `M2` is directly above it and a 1 mm line leaves on `M2`. Port 1 is the `M1` line's end, port 2
the `M2` line's.

- `via/` joins the two pads with a 150 µm square via: the two-port, PSV-3's `one-region/via` layout.
- `gap/` has no via. Port 3 is an internal port at the pads' centre, on `M2`, whose Return is `M1` (the label's
  `"PortReturnLevel": "M1"`). In the planar run it is the gap in a 150 µm via the run grows between the pads; in 3D it
  is a vertical lumped sheet 300 µm wide from the `M2` pad down to the `M1` pad (`Ports3D` `"Return": "M1"`, which
  agrees with the label).

## The runs

Ports 1 and 2 are wave ports in 3D and de-embedded edge ports in the planar runs. 1, 5 and 10 GHz.

| File | Setup | Size | Wall |
|---|---|---|---|
| `refs/via-emerge.s2p`, `refs/gap-emerge.s3p` | `*/em/emerge.cem`, EMerge Accurate | 2,961 / 2,955 tetrahedra | 5 s each |
| `refs/via-emerge-fine.s2p`, `refs/gap-emerge-fine.s3p` | `*/em/emerge-fine.cem`: λ/20 elements, edge 0.075, 5 mesh passes | 10,021 / 9,766 tetrahedra | 9 s each |
| `refs/via-planar.s2p` | `via/em/planar.cem` | 1,243 unknowns | 18 s |
| `refs/gap-planar.s3p` | `gap/em/planar.cem` | 1,299 unknowns | 40 s |

## What they show

Worst |ΔS| over every entry, and the complex VSWR between the two answers' reflections:

| Pair | 1 GHz | 5 GHz | 10 GHz |
|---|---|---|---|
| EMerge Accurate vs fine, `via` | 0.0029 (S11 1.006) | 0.0136 (1.028) | 0.0241 (1.051) |
| EMerge Accurate vs fine, `gap` | 0.0027 (S33 1.005) | 0.0134 (1.023) | 0.0252 (1.044) |
| **Planar vs EMerge fine, `via`** | 0.0024 (S11 1.005) | 0.0118 (1.024) | 0.0201 (1.043) |
| **Planar vs EMerge fine, `gap`** | 0.0024 (S33 1.002) | 0.0118 (1.013) | 0.0226 (1.026) |
| EMerge fine: `gap` with port 3 shorted vs `via` | 0.0011 (S11 1.002) | 0.0056 (1.010) | 0.0105 (1.018) |

The planar kernel and EMerge agree on both structures more closely than EMerge's two meshes agree with each other.
Shorting port 3 gives back the via two-port to within EMerge's own mesh spread: a 300 µm sheet and a 150 µm via are
the same path at this size.

**Port 3 has a closed form at low frequency.** With ports 1 and 2 terminated in 50 Ω, port 3 drives the two lines in
series through their terminations and the ground plane, so it sees 100 Ω: S33 = 1/3 and S31 = −S32 = −2/3 (the
+ terminal is on `M2`, port 2's line). EMerge fine at 1 GHz: S33 = 0.334 + 0.005j (Z = 100.2 + 1.1j Ω), S31 =
−0.665 + 0.046j, S32 = 0.666 − 0.026j. At 10 GHz Z = 108.8 + 9.1j Ω. Reciprocal to 4.5e-4. Planar at 1 GHz:
S33 = 0.334 + 0.006j (Z = 100.2 + 1.3j Ω), S31 = −0.665 + 0.045j, S32 = 0.666 − 0.026j; at 10 GHz Z = 110.2 + 11.4j Ω.
Reciprocal to 4e-9 (the file's digits).

**Loaded with a capacitor across port 3** (the use the port exists for), |S21|, planar / EMerge fine:

| Port 3 load | 1 GHz | 5 GHz | 10 GHz |
|---|---|---|---|
| open | −39.25 / −38.81 dB | −25.12 / −24.70 dB | −18.63 / −18.27 dB |
| 0.5 pF | −10.13 / −10.12 dB | −0.94 / −0.98 dB | −0.05 / −0.07 dB |
| 1 pF | −5.28 / −5.28 dB | −0.17 / −0.19 dB | −0.06 / −0.06 dB |
| short | −0.01 / −0.01 dB | −0.08 / −0.07 dB | −0.25 / −0.23 dB |
