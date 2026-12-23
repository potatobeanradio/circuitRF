#!/usr/bin/env python3
"""Closed-form references for the line field solver, computed outside circuitRF.

Hammerstad-Jensen static microstrip, with the thickness correction, and Cohn's
centred stripline scaled by Wheeler's thick-to-thin ratio. Run from the repo root:

    python3 testdata/line-solver/gen_refs.py
"""
import json
import math
from pathlib import Path


def agm(a, b):
    for _ in range(64):
        if abs(a - b) <= 1e-16 * a:
            break
        a, b = 0.5 * (a + b), math.sqrt(a * b)
    return 0.5 * (a + b)


def elliptic_ratio(k, kp):
    return agm(1.0, k) / agm(1.0, kp)


ETA0 = 4.0 * math.pi * 1e-7 * 2.99792458e8


def hj_f(u):
    return 6.0 + (2.0 * math.pi - 6.0) * math.exp(-((30.666 / u) ** 0.7528))


def hj_z0_air(u):
    return 60.0 * math.log(hj_f(u) / u + math.sqrt(1.0 + (2.0 / u) ** 2))


def hj_a(u):
    u4 = u * u * u * u
    term1 = math.log((u4 + (u / 52.0) ** 2) / (u4 + 0.432)) / 49.0
    term2 = math.log(1.0 + (u / 18.1) ** 3) / 18.7
    return 1.0 + term1 + term2


def hj_b(er):
    return 0.564 * (((er - 0.9) / (er + 3.0)) ** 0.053)


def hj_eeff(u, er):
    avg = (er + 1.0) / 2.0
    diff = (er - 1.0) / 2.0
    return avg + diff * ((1.0 + 10.0 / u) ** (-hj_a(u) * hj_b(er)))


def hj_widths(w_over_h, t_over_h, er):
    if t_over_h <= 0:
        return w_over_h, w_over_h
    coth = 1.0 / math.tanh(math.sqrt(6.517 * w_over_h))
    du1 = (t_over_h / math.pi) * math.log(1.0 + (4.0 * math.e) / (t_over_h * coth * coth))
    sech = 1.0 / math.cosh(math.sqrt(er - 1.0))
    du_r = 0.5 * du1 * (1.0 + sech)
    return w_over_h + du1, w_over_h + du_r


def hammerstad_jensen(w, h, t, er):
    u1, ur = hj_widths(w / h, t / h, er)
    e_r = hj_eeff(ur, er)
    z_r = hj_z0_air(ur)
    ratio = hj_z0_air(u1) / z_r if t / h > 0 else 1.0
    return z_r / math.sqrt(e_r), e_r * ratio * ratio


def centred_exact_air(w, b):
    x = math.pi * w / (2 * b)
    return ETA0 / 4 * elliptic_ratio(1 / math.cosh(x), math.tanh(x))


def wheeler_air(w, b, t):
    dw = 0.0
    if t > 0:
        x = t / b
        m = 2 / (1 + 2.0 / 3.0 * x / (1 - x))
        inner = (x / (2 - x)) ** 2 + (0.0796 * x / (w / b + 1.1 * x)) ** m
        dw = (b - t) * x / (math.pi * (1 - x)) * (1 - 0.5 * math.log(inner))
    r = (b - t) / (w + dw)
    q = 8 / math.pi * r
    return ETA0 / (4 * math.pi) * math.log(1 + 4 / math.pi * r * (q + math.sqrt(q * q + 6.27)))


def centred_air(w, b, t):
    if t > 0:
        return centred_exact_air(w, b) * (wheeler_air(w, b, t) / wheeler_air(w, b, 0))
    return centred_exact_air(w, b)


def main():
    w, h, t, er = 1.10e-3, 508e-6, 17.5e-6, 3.66
    z0, eeff = hammerstad_jensen(w, h, t, er)
    sw, st, sh, ser = 180e-6, 35e-6, 200e-6, 3.66
    sz0 = centred_air(sw, 2 * sh + st, st) / math.sqrt(ser)
    refs = {
        "source": "Published closed forms, computed outside circuitRF: Hammerstad-Jensen static microstrip with the thickness correction, and Cohn's centred stripline with Wheeler's thickness ratio.",
        "thinMicrostrip": {
            "wMeters": w, "hMeters": h, "tMeters": t, "er": er,
            "z0Ohms": z0, "eeff": eeff, "z0Tolerance": 0.005,
        },
        "centredStripline": {
            "wMeters": sw, "hMeters": sh, "tMeters": st, "er": ser,
            "z0Ohms": sz0, "eeff": ser, "z0Tolerance": 0.015, "eeffTolerance": 0.005,
        },
    }
    out = Path(__file__).with_name("refs.json")
    out.write_text(json.dumps(refs, indent=2) + "\n")
    print(out)


if __name__ == "__main__":
    main()
