# BST-3 Part A: complex VSWR (s = (z2 - z1)/(z2 + conj z1), as RfHelpers.VswrFromZ) and |ΔS| at 50 Ω between every Z_in the
# harness wrote (BST3_OUT, JSON lines) and the 3D reference (round_gold / round_pec Touchstones, via zin.py's reader).
#   python3 compare.py <rows.jsonl> <gold.s1p> <pec.s1p> [case-filter]
import json, sys, math, cmath, importlib.util, os
spec = importlib.util.spec_from_file_location("zin", os.path.join(os.path.dirname(__file__), "..", "pcm7", "zin.py"))
def read(p):
    fmt, unit, z0 = "MA", 1e9, 50.0; rows = {}
    for line in open(p, encoding="utf-8"):
        line = line.split("!")[0].strip()
        if not line: continue
        if line.startswith("#"):
            t = line[1:].upper().split(); unit = {"HZ": 1, "KHZ": 1e3, "MHZ": 1e6, "GHZ": 1e9}.get(t[0], 1e9); fmt = t[2]; z0 = float(t[4]); continue
        v = [float(x) for x in line.split()]
        g = complex(v[1], v[2]) if fmt == "RI" else cmath.rect(v[1], math.radians(v[2])) if fmt == "MA" else cmath.rect(10 ** (v[1] / 20), math.radians(v[2]))
        rows[round(v[0] * unit / 1e9, 6)] = z0 * (1 + g) / (1 - g)
    return rows
def vswr(z1, z2):
    s = abs((z2 - z1) / (z2 + z1.conjugate())); return (1 + s) / (1 - s)
def gam(z): return (z - 50) / (z + 50)
rows = [json.loads(l) for l in open(sys.argv[1])]
filt = sys.argv[4] if len(sys.argv) > 4 else ""
gold, pec = read(sys.argv[2]), read(sys.argv[3])
print("| case | mesh | f GHz | L (pH) | via R (mΩ) | VSWR vs 3D | |ΔS| vs 3D |")
print("|---|---|---|---|---|---|---|")
for f in sorted(gold):
    w = 2 * math.pi * f * 1e9
    print(f"| 3D | Palace | {f:g} | {gold[f].imag / w * 1e12:.3f} | {(gold[f].real - pec[f].real) * 1e3:.3f} | — | — |")
for r in rows:
    if filt not in r["Case"]: continue
    f = round(r["FGHz"], 6); z = complex(r["ZgRe"], r["ZgIm"]); w = 2 * math.pi * f * 1e9
    ref = gold.get(f)
    v = f"{vswr(ref, z):.3f}" if ref else "—"; d = f"{abs(gam(z) - gam(ref)):.2e}" if ref else "—"
    print(f"| {r['Case']} | {r['Bc']} {r['Across']} | {f:g} | {z.imag / w * 1e12:.3f} | {(r['ZgRe'] - r['ZpRe']) * 1e3:.3f} | {v} | {d} |")
