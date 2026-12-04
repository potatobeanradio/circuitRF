# BST-3 Part A: the comparison against 3D with the LOOP's own planar-vs-3D error removed. The control (the same loop closed by
# a 2 µm sheet, no via) is solved in both; every planar Z_in is corrected by Z_ctrl,3D − Z_ctrl,planar before the complex VSWR
# and |ΔS| against the 3D via loop. Pairwise matrix between the named cases on the raw (uncorrected) impedances.
#   python3 corrected.py <kgon.jsonl> <control.jsonl> <gold.s1p> <pec.s1p> <control.s1p> [case,case,... for the pairwise matrix]
import json, sys, math, cmath
def read(p):
    fmt, unit, z0 = "MA", 1e9, 50.0; rows = {}
    for line in open(p, encoding="utf-8"):
        line = line.split("!")[0].strip()
        if not line: continue
        if line.startswith("#"):
            t = line[1:].upper().split(); unit = {"HZ": 1, "KHZ": 1e3, "MHZ": 1e6, "GHZ": 1e9}.get(t[0], 1e9); fmt = t[2]; z0 = float(t[4]); continue
        v = [float(x) for x in line.split()]
        g = complex(v[1], v[2]) if fmt == "RI" else cmath.rect(v[1], math.radians(v[2]))
        rows[round(v[0] * unit / 1e9, 6)] = z0 * (1 + g) / (1 - g)
    return rows
def vswr(z1, z2):
    s = abs((z2 - z1) / (z2 + z1.conjugate())); return (1 + s) / (1 - s)
def gam(z): return (z - 50) / (z + 50)
rows = [json.loads(l) for l in open(sys.argv[1])]
ctl = {round(r["FGHz"], 6): complex(r["ZgRe"], r["ZgIm"]) for r in map(json.loads, open(sys.argv[2]))}
gold, pec, c3 = read(sys.argv[3]), read(sys.argv[4]), read(sys.argv[5])
print("| case | mesh | f GHz | L − L_ctrl (pH) | Δ vs 3D (pH) | via R (mΩ) | Δ vs 3D | corrected VSWR vs 3D | corrected |ΔS| |")
print("|---|---|---|---|---|---|---|---|---|")
for f in sorted(gold):
    w = 2 * math.pi * f * 1e9
    print(f"| 3D | Palace | {f:g} | {(gold[f].imag - c3[f].imag) / w * 1e12:.3f} | — | {(gold[f].real - pec[f].real) * 1e3:.3f} | — | — | — |")
for r in rows:
    f = round(r["FGHz"], 6); w = 2 * math.pi * f * 1e9
    z = complex(r["ZgRe"], r["ZgIm"]); zc = z + (c3[f] - ctl[f])
    dl = (z.imag - ctl[f].imag) / w * 1e12; dl3 = (gold[f].imag - c3[f].imag) / w * 1e12
    vr = (r["ZgRe"] - r["ZpRe"]) * 1e3; vr3 = (gold[f].real - pec[f].real) * 1e3
    print(f"| {r['Case']} | {r['Bc']} | {f:g} | {dl:.3f} | {dl - dl3:+.3f} | {vr:.3f} | {100 * (vr - vr3) / vr3:+.1f} % | {vswr(gold[f], zc):.3f} | {abs(gam(zc) - gam(gold[f])):.2e} |")
if len(sys.argv) > 6:
    names = sys.argv[6].split(";")
    pick = {}
    for r in rows:
        key = f"{r['Case']} {r['Bc']}"
        for n in names:
            if key.startswith(n): pick.setdefault(n, {})[round(r["FGHz"], 6)] = complex(r["ZgRe"], r["ZgIm"])
    for f in sorted(gold):
        print(f"\nPairwise complex VSWR / |ΔS| at {f:g} GHz (raw Z_in)\n")
        print("| | " + " | ".join(names) + " |"); print("|---" * (len(names) + 1) + "|")
        for a in names:
            print(f"| {a} | " + " | ".join(f"{vswr(pick[a][f], pick[b][f]):.3f} / {abs(gam(pick[a][f]) - gam(pick[b][f])):.1e}" for b in names) + " |")
