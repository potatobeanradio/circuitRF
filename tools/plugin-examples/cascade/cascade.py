"""A cascade of ideal line sections into a load: the example of a plugin DOCUMENT (contract version 2).

It shows each thing version 2 adds, in one small tool:

- a document type, `.ccascade`: circuitRF owns New, Open, Save, undo and the dirty mark, and stores the parameters and
  the `state` this plugin returns (the points kept with "Keep this point");
- a table parameter, `sections`, whose rows come and go, with messages addressed to a row (`param`, `row`);
- a document parameter, `base`: another cascade this one builds on. circuitRF sends that document's own content,
  refuses a loop, and sends `event {kind: "reference"}` when the file changes;
- a step list, each step's state set in `steps`;
- a slider, `f`, sent while it moves, drawn as a cursor on the response plot, and a marker bound to the centre;
- plot data as a binary payload.

The arithmetic: sections are listed from the input to the load, a base cascade's sections come first, and each section
of characteristic impedance Z0 and electrical length theta (degrees at the centre frequency, scaling with frequency)
turns the impedance after it into Z0 (Z + j Z0 tan theta) / (Z0 + j Z tan theta). S11 is against 50 ohms.

It speaks the plugin frame on stdin/stdout by itself:

    [uint32 jsonLen][uint32 binLen][json bytes][binLen bytes of int64], little-endian
"""
import cmath
import json
import math
import struct
import sys

Z_REF = 50.0
POINTS = 201


def read_exact(n):
    buf = b""
    while len(buf) < n:
        chunk = sys.stdin.buffer.read(n - len(buf))
        if not chunk:
            return None
        buf += chunk
    return buf


def read_frame():
    head = read_exact(8)
    if head is None:
        return None
    json_len, bin_len = struct.unpack("<II", head)
    body = read_exact(json_len)
    if bin_len:
        read_exact(bin_len)
    return json.loads(body.decode("utf-8"))


def send(message, payload=()):
    data = json.dumps(message).encode("utf-8")
    blob = struct.pack("<%dq" % len(payload), *payload) if payload else b""
    sys.stdout.buffer.write(struct.pack("<II", len(data), len(blob)) + data + blob)
    sys.stdout.buffer.flush()


def value(p):
    return p["value"] if isinstance(p, dict) else p


def sections_of(params, depth=0):
    """The sections in use, a base cascade's first. circuitRF has already refused a loop; the depth is a backstop."""
    own = [s for s in params.get("sections") or [] if s.get("on", True)]
    base = params.get("base")
    if isinstance(base, dict) and depth < 16:
        return sections_of(base.get("params") or {}, depth + 1) + own
    return own


def gamma(freq, f0, rl, sections):
    z = complex(rl)
    for s in reversed(sections):
        z0 = value(s["z0"])
        t = math.tan(math.radians(float(s["deg"])) * freq / f0)
        if abs(t) > 1e12:
            z = z0 * z0 / z if z != 0 else complex(1e12)
        else:
            z = z0 * (z + 1j * z0 * t) / (z0 + 1j * z * t)
    return (z - Z_REF) / (z + Z_REF)


def db(g):
    return 20 * math.log10(max(abs(g), 1e-12))


def bits(values):
    return list(struct.unpack("<%dq" % len(values), struct.pack("<%dd" % len(values), *values)))


def answer(msg, state):
    params = msg.get("params") or {}
    f0, rl, f = value(params["f0"]), value(params["rl"]), value(params["f"])
    sections = sections_of(params)
    if msg.get("type") == "action" and msg.get("name") == "keep":
        kept = list((state or {}).get("kept") or [])
        kept.append({"f": f, "s11": round(db(gamma(f, f0, rl, sections)), 2)})
        state = {"kept": kept[-5:]}

    freqs = [f0 * (0.5 + i / (POINTS - 1)) for i in range(POINTS)]
    gs = [gamma(x, f0, rl, sections) for x in freqs]
    payload = bits(freqs) + bits([g.real for g in gs]) + bits([g.imag for g in gs])
    n = POINTS
    response = {
        "data": {
            "axes": {"freq": {"unit": "Hz", "values": {"at": 0, "count": n}}},
            "cubes": {"S11": {"axes": ["freq"], "kind": "complex", "re": {"at": n, "count": n}, "im": {"at": 2 * n, "count": n}}},
        },
        "plot": {
            "y": {"label": "dB", "min": -40, "max": 0},
            "traces": [{"cube": "S11", "y": "db20"}],
            "markers": [{"trace": "S11", "bind": "f0"}],
            "cursors": [{"bind": "f", "label": "f"}],
        },
    }

    messages = []
    for i, s in enumerate(params.get("sections") or []):
        z0 = value(s["z0"])
        if z0 > 150 or z0 < 10:
            messages.append({"severity": "warning", "text": "%.0f ohms is hard to make" % z0, "param": "sections", "row": i + 1, "column": "z0"})
        elif float(s["deg"]) == 0:
            messages.append({"severity": "info", "text": "No length", "param": "sections", "row": i + 1})

    at_f, at_f0 = db(gamma(f, f0, rl, sections)), db(gamma(f0, f0, rl, sections))
    kept = (state or {}).get("kept") or []
    steps = {
        "load": "done",
        "sections": "attention" if any(m["severity"] == "warning" for m in messages) else "done",
        "response": "done" if at_f0 < -20 else "inProgress",
        "keep": "done" if kept else "notStarted",
    }
    reply = {
        "type": "reply", "id": msg["id"],
        "readouts": {
            "match": "S11 %.1f dB at %.3f GHz" % (at_f, f / 1e9),
            "kept": "; ".join("%.3f GHz: %.1f dB" % (k["f"] / 1e9, k["s11"]) for k in kept) or "none",
        },
        "views": {"response": response},
        "messages": messages,
        "steps": steps,
        "state": state,
    }
    return reply, payload


def main():
    while True:
        msg = read_frame()
        if msg is None or msg.get("type") == "bye":
            return
        kind = msg.get("type")
        if kind == "hello":
            send({"type": "hello", "apiVersion": 2})
        elif kind in ("update", "action", "event"):
            try:
                reply, payload = answer(msg, msg.get("state"))
            except Exception as e:  # a value this arithmetic cannot take: say so, keep running
                reply, payload = {"type": "reply", "id": msg["id"], "messages": [{"severity": "error", "text": str(e)}]}, []
            send(reply, payload)
        elif kind == "commit":
            send({"type": "placed", "id": msg["id"], "cells": [],
                  "messages": [{"severity": "info", "text": "This example places nothing."}]})


if __name__ == "__main__":
    main()
