# Z_in, L and R from a one-port Touchstone (RI or MA, any unit), and the via-only R from a gold/PEC pair.
import sys, math, cmath
def read(p):
    fmt, unit, z0 = "MA", 1e9, 50.0; rows = []
    for line in open(p, encoding="utf-8"):
        line = line.split("!")[0].strip()
        if not line: continue
        if line.startswith("#"):
            t = line[1:].upper().split()
            unit = {"HZ": 1, "KHZ": 1e3, "MHZ": 1e6, "GHZ": 1e9}.get(t[0], 1e9)
            fmt = t[2]; z0 = float(t[4]); continue
        v = [float(x) for x in line.split()]
        f = v[0] * unit
        if fmt == "RI": g = complex(v[1], v[2])
        elif fmt == "MA": g = cmath.rect(v[1], math.radians(v[2]))
        else: g = cmath.rect(10 ** (v[1] / 20), math.radians(v[2]))
        rows.append((f, z0 * (1 + g) / (1 - g)))
    return rows
gold = read(sys.argv[1]); pec = read(sys.argv[2]) if len(sys.argv) > 2 else None
print("| f GHz | Z_in (Ω) | L (pH) | R (mΩ) | via R (mΩ) |"); print("|---|---|---|---|---|")
for k, (f, z) in enumerate(gold):
    w = 2 * math.pi * f
    vr = (z.real - pec[k][1].real) * 1e3 if pec else float("nan")
    print(f"| {f/1e9:g} | {z.real:.5f}+j{z.imag:.5f} | {z.imag/w*1e12:.3f} | {z.real*1e3:.3f} | {vr:.3f} |")
