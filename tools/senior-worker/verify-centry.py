"""Checks the C-entry worker (centry_worker.c) against the invented library in tools/fake-model-lib.

    python3 verify-centry.py <worker> <fake_centry.dll> [--wine <wine64>]

Everything here is a property of a RUNNING worker talking the device-worker protocol: the model's
entry run against the host context, the map file's bindings, branch currents and charges turned into
per-pin values and Jacobians, noise outputs served as noise sources, and a fault that fails one evaluation
and leaves the worker serving.
Exit 0 when every check passes.
"""

import json
import os
import struct
import subprocess
import sys
import tempfile

failures = []


def check(name, ok, detail=""):
    print(("  PASS  " if ok else "  FAIL  ") + name + (("  -- " + detail) if detail else ""))
    if not ok:
        failures.append(name)


class Worker:
    def __init__(self, cmd, log):
        # stderr to a FILE, never a pipe nobody drains (see verify-windows-drive.py).
        self.p = subprocess.Popen(cmd, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=log)

    def call(self, obj, payload=b""):
        j = json.dumps(obj).encode()
        self.p.stdin.write(struct.pack("<II", len(j), len(payload)) + j + payload)
        self.p.stdin.flush()
        head = self.p.stdout.read(8)
        if len(head) < 8:
            raise RuntimeError("the worker closed its output")
        jl, bl = struct.unpack("<II", head)
        return json.loads(self.p.stdout.read(jl)), self.p.stdout.read(bl)

    def eval(self, handle, v):
        n = len(v)
        r, b = self.call({"cmd": "eval", "handle": handle, "count": 1}, struct.pack("<%dd" % n, *v))
        a = struct.unpack("<%dd" % (len(b) // 8), b)
        st, body = a[0], a[1:]
        I, Q = body[:n], body[n:2 * n]
        G = [body[2 * n + i * n: 2 * n + (i + 1) * n] for i in range(n)]
        C = [body[2 * n + n * n + i * n: 2 * n + n * n + (i + 1) * n] for i in range(n)]
        return r, st, I, Q, G, C

    def close(self):
        try:
            self.call({"cmd": "shutdown"})
        except Exception:
            pass
        self.p.wait(timeout=30)


def expected(v, Is, N=1.0, Cj=1e-12, Gm=0.05, Go=0.002):
    """The fixture's own equations, written again here from its header comment."""
    import math
    nvt = N * 0.025852
    v1, v2 = v[0] - v[1], v[2] - v[1]
    i1 = Is * (math.exp(v1 / nvt) - 1)
    i2 = Gm * v1 + Go * v2
    q1 = Cj * v1
    return [i1, -i1 - i2, i2], [q1, -q1, 0.0]


def main():
    args = sys.argv[1:]
    wine = None
    if "--wine" in args:
        k = args.index("--wine"); wine = args[k + 1]; del args[k:k + 2]
    worker_path, lib = args[0], args[1]
    tmp = tempfile.mkdtemp(prefix="crf-centry-")
    defaults = {"Is": 1e-14, "N": 1, "Cj": 1e-12, "Gm": 0.05, "Go": 0.002}
    full = os.path.join(tmp, "map.json")
    json.dump({"entry": "crf_fake_centry_init", "callbacks": {"crf_fake_exp": "exp"}, "defaults": defaults},
              open(full, "w"))
    partial = os.path.join(tmp, "map-partial.json")
    json.dump({"entry": "crf_fake_centry_init", "callbacks": {"crf_fake_exp": "exp"},
               "defaults": {k: v for k, v in defaults.items() if k != "Go"}}, open(partial, "w"))
    log = open(os.path.join(tmp, "worker.log"), "w")

    def start(mapfile):
        cmd = [worker_path, lib, mapfile]
        return Worker([wine] + cmd if wine else cmd, log)

    w = start(full)
    r, _ = w.call({"cmd": "describe"})
    types = {t["typeId"]: t for t in r.get("types", [])}
    check("describe lists every model", set(types) == {"CRF_CENTRY_DIODE", "CRF_CENTRY_TRAP", "CRF_CENTRY_CHANNEL"},
          str(list(types)))
    d = types.get("CRF_CENTRY_DIODE", {})
    check("a model's pins are its terminal signature", d.get("externalPinCount") == 3)
    check("a model's parameters are its parameter table",
          [p["name"] for p in d.get("params", [])] == ["Is", "N", "Cj", "Gm", "Go"])

    check("describe lists the model's noise sources between its terminals' nodes",
          d.get("noise") == [{"name": "N_thermal", "nodes": [2, 1]}, {"name": "N_shot", "nodes": [0, 1]}],
          str(d.get("noise")))

    r, _ = w.call({"cmd": "defaults", "typeId": "CRF_CENTRY_DIODE"})
    got = {p["name"]: p["value"] for p in r.get("params", [])}
    check("defaults come from the map file", got == defaults, str(got))

    r, _ = w.call({"cmd": "create", "typeId": "CRF_CENTRY_DIODE", "params": {"Is": 2e-14}, "temperatureK": 300.15})
    check("create succeeds and its probe evaluates", r.get("ok") and r.get("probeEval") is True, str(r))
    h = r.get("handle", -1)

    worst = 0.0
    for v in ([0.0, 0.0, 0.0], [0.6, 0.0, 1.0], [0.75, 0.1, -0.5], [-1.0, 0.2, 3.0]):
        _, st, I, Q, G, C = w.eval(h, v)
        Ie, Qe = expected(v, 2e-14)
        rel = max((abs(a - b) / abs(b) for a, b in zip(I + Q, Ie + Qe) if abs(b) > 1e-18),
                  default=max(abs(a) for a in I + Q))
        worst = max(worst, rel)
        check("eval at %s: status 1" % v, st == 1.0)
    check("currents and charges equal the fixture's equations (worst %.1e)" % worst, worst < 1e-12)
    check("pin currents sum to zero", abs(sum(I)) < 1e-15 and abs(sum(Q)) < 1e-24)

    # The Jacobians, against finite differences of the worker's own currents and charges.
    v0 = [0.7, 0.05, 1.5]
    _, _, I0, Q0, G0, C0 = w.eval(h, v0)
    gerr = cerr = 0.0
    for j in range(3):
        dv = 1e-7
        vp = list(v0); vp[j] += dv
        vm = list(v0); vm[j] -= dv
        _, _, Ip, Qp, _, _ = w.eval(h, vp)
        _, _, Im, Qm, _, _ = w.eval(h, vm)
        for i in range(3):
            gfd = (Ip[i] - Im[i]) / (2 * dv)
            cfd = (Qp[i] - Qm[i]) / (2 * dv)
            gerr = max(gerr, abs(G0[i][j] - gfd) / max(1e-9, abs(gfd)))
            cerr = max(cerr, abs(C0[i][j] - cfd) / max(1e-15, abs(cfd)))
    check("G is dI/dV, both controls stamped (worst %.1e)" % gerr, gerr < 1e-5)
    check("C is dQ/dV (worst %.1e)" % cerr, cerr < 1e-5)

    # Noise: the densities the evaluation writes, the same at every frequency, per bias in a batch.
    kB, q = 1.380649e-23, 1.602176634e-19
    def noise_expected(v):
        i1 = expected(v, 2e-14)[0][0]
        return [4 * kB * 300 * 0.002, 2 * q * abs(i1)]
    freqs = [1e6, 1e9, 2e10]
    v = [0.65, 0.0, 1.0]
    r, b = w.call({"cmd": "noise", "handle": h, "freqCount": 3}, struct.pack("<6d", *(v + freqs)))
    got = struct.unpack("<%dd" % (len(b) // 8), b)
    want = noise_expected(v) * 3
    err = max(abs(a - e) / e for a, e in zip(got, want)) if len(got) == len(want) else 1.0
    check("noise: sourceCount 2, one density per source per frequency, the model's own (worst %.1e)" % err,
          r.get("sourceCount") == 2 and r.get("freqCount") == 3 and err < 1e-12, str(r))
    states = [[0.6, 0.0, 1.0], [0.7, 0.05, 1.5]]
    r, b = w.call({"cmd": "noise_batch", "handle": h, "count": 2, "freqCount": 2},
                  struct.pack("<8d", *(states[0] + states[1] + [1e9, 2e9])))
    got = struct.unpack("<%dd" % (len(b) // 8), b)
    want = [x for st in states for x in noise_expected(st) * 2]
    err = max(abs(a - e) / e for a, e in zip(got, want)) if len(got) == len(want) else 1.0
    check("noise_batch: each state's densities at each frequency, state-major (worst %.1e)" % err,
          r.get("count") == 2 and err < 1e-12, str(r))
    r, _ = w.call({"cmd": "noise", "handle": h, "freqCount": 2}, struct.pack("<4d", 0.6, 0.0, 1.0, 1e9))
    check("a noise payload of the wrong length is refused", r.get("ok") is False, str(r))

    r, _ = w.call({"cmd": "create", "typeId": "CRF_CENTRY_TRAP", "params": {}})
    check("a model that calls an unbound slot still creates", r.get("ok") is True, str(r))
    check("... and its probe does not evaluate", r.get("probeEval") is False, str(r))
    ht = r.get("handle", -1)
    _, st, _, _, _, _ = w.eval(ht, [0.6, 0.0, 1.0])
    check("its evaluation fails rather than returning numbers", st == 0.0)
    _, st, I, _, _, _ = w.eval(h, [0.6, 0.0, 1.0])
    check("the worker keeps serving the other instance after the fault", st == 1.0 and abs(I[2] - 0.032) < 1e-12)

    r, _ = w.call({"cmd": "destroy", "handle": ht})
    check("destroy", r.get("ok") is True)
    w.close()

    w = start(partial)
    r, _ = w.call({"cmd": "create", "typeId": "CRF_CENTRY_DIODE", "params": {}})
    check("an argument nothing gives a value to refuses the create, naming it",
          r.get("ok") is False and "'Go'" in r.get("error", ""), r.get("error", ""))
    r, _ = w.call({"cmd": "create", "typeId": "CRF_CENTRY_DIODE", "params": {"Go": 0.002}})
    check("... and the instance can supply it", r.get("ok") is True, str(r))
    w.close()

    # A temperature list written with whitespace before its ']' and followed by a key spelled like an argument:
    # only the listed argument takes the device temperature, never one named after the list.
    spaced = os.path.join(tmp, "map-spaced.json")
    json.dump({"entry": "crf_fake_centry_init", "callbacks": {"crf_fake_exp": "exp"},
               "temperature": ["Tx"], "defaults": defaults}, open(spaced, "w"), indent=1)
    w = start(spaced)
    r, _ = w.call({"cmd": "create", "typeId": "CRF_CENTRY_DIODE", "params": {}, "temperatureK": 350.0})
    check("a temperature list ends at its bracket", r.get("ok") is True, str(r))
    w.close()

    # An argument listed in "celsius" takes the device temperature converted from kelvin; its own default is Celsius.
    cel = os.path.join(tmp, "map-celsius.json")
    json.dump({"entry": "crf_fake_centry_init", "callbacks": {"crf_fake_exp": "exp"},
               "models": {"CRF_CENTRY_DIODE": {"temperature": ["Go"], "celsius": ["Go", "Cj"], "defaults": defaults}}},
              open(cel, "w"))
    w = start(cel)
    r, _ = w.call({"cmd": "create", "typeId": "CRF_CENTRY_DIODE", "params": {}, "temperatureK": 350.0})
    check("a celsius argument creates", r.get("ok") is True, str(r))
    w.close()
    # Thermal noise the map adds: 4kT g per pair, g = -(G[a][b] + G[b][a])/2 at the bias, served as 0 when negative.
    kB, T = 1.380649e-23, 300.15
    th = os.path.join(tmp, "map-thermal.json")
    json.dump({"entry": "crf_fake_centry_init", "callbacks": {"crf_fake_exp": "exp"}, "defaults": defaults,
               "models": {"CRF_CENTRY_DIODE": {"thermalNoise": "all"},
                          "CRF_CENTRY_TRAP": {"thermalNoise": [[2, 1]]},
                          "CRF_CENTRY_CHANNEL": {"thermalNoise": "all", "thermalLoops": [[2, 4, 2.0]],
                                                 "thermalSkip": [3, 5]}}}, open(th, "w"))
    w = start(th)
    r, _ = w.call({"cmd": "describe"})
    types = {t["typeId"]: t for t in r.get("types", [])}
    check("\"all\": the model's own sources, then every pair its current branches couple",
          [s["nodes"] for s in types["CRF_CENTRY_DIODE"]["noise"]] == [[2, 1], [0, 1], [0, 1], [0, 2], [1, 2]],
          str(types["CRF_CENTRY_DIODE"]["noise"]))
    check("... a pair through a closed loop is found, and no pair touches a loop or skipped terminal",
          [s["nodes"] for s in types["CRF_CENTRY_CHANNEL"]["noise"]] == [[0, 1]], str(types["CRF_CENTRY_CHANNEL"]["noise"]))
    r, _ = w.call({"cmd": "create", "typeId": "CRF_CENTRY_DIODE", "params": {}, "temperatureK": T})
    v = [0.65, 0.0, 1.0]
    r, b = w.call({"cmd": "noise", "handle": r["handle"], "freqCount": 1}, struct.pack("<4d", *(v + [1e9])))
    got = struct.unpack("<%dd" % (len(b) // 8), b)
    import math
    gd = 1e-14 * math.exp(0.65 / 0.025852) / 0.025852
    want = [4 * kB * T * (gd + 0.025), 0.0, 4 * kB * T * (0.002 + 0.025)]
    err = max(abs(a - e) / max(e, 1e-30) for a, e in zip(got[2:], want)) if len(got) == 5 else 1.0
    check("... each pair's density is 4kT times its symmetric weight, a negative one served as 0 (worst %.1e)" % err,
          err < 1e-9, str(got))
    r, _ = w.call({"cmd": "create", "typeId": "CRF_CENTRY_TRAP", "params": {}, "temperatureK": T})
    check("listed pairs: served after the model's own", r.get("ok") is True
          and [s["nodes"] for s in types["CRF_CENTRY_TRAP"]["noise"]] == [[2, 1], [0, 1], [2, 1]], str(r))
    r, _ = w.call({"cmd": "create", "typeId": "CRF_CENTRY_CHANNEL", "params": {"Go": -6.0}, "temperatureK": T})
    r, b = w.call({"cmd": "noise", "handle": r["handle"], "freqCount": 1}, struct.pack("<7d", 0.3, 0.1, 0, 0, 0.2, 0, 1e9))
    got = struct.unpack("<%dd" % (len(b) // 8), b)
    want = 4 * kB * T * 2.0 * 0.05 * 6.0          # R Gm |Go|: the channel conductance the loop closes
    check("a loop is closed before the conductance is read: 4kT R Gm |Go|", len(got) == 1 and abs(got[0] / want - 1) < 1e-9,
          str(got))
    check("a model given thermal noise declares the instance parameter thermalNoise, default 1",
          [p["name"] for p in types["CRF_CENTRY_CHANNEL"]["params"]][-1] == "thermalNoise", str(types["CRF_CENTRY_CHANNEL"]["params"]))
    r, _ = w.call({"cmd": "defaults", "typeId": "CRF_CENTRY_CHANNEL"})
    check("... and lists its default", {p["name"]: p["value"] for p in r.get("params", [])}.get("thermalNoise") == 1, str(r))
    r, _ = w.call({"cmd": "create", "typeId": "CRF_CENTRY_CHANNEL", "params": {"Go": -6.0, "thermalNoise": 0}, "temperatureK": T})
    r, b = w.call({"cmd": "noise", "handle": r["handle"], "freqCount": 1}, struct.pack("<7d", 0.3, 0.1, 0, 0, 0.2, 0, 1e9))
    got = struct.unpack("<%dd" % (len(b) // 8), b)
    check("thermalNoise=0 serves zero in each thermal source's place", got == (0.0,), str(got))
    w.close()
    for bad in ({"thermalNoise": [[0]]}, {"thermalNoise": "all", "thermalLoops": [[2, 2, 1.0]]},
                {"thermalNoise": "all", "thermalSkip": [9]}):
        m = os.path.join(tmp, "map-bad.json")
        json.dump({"entry": "crf_fake_centry_init", "callbacks": {"crf_fake_exp": "exp"}, "defaults": defaults,
                   "models": {"CRF_CENTRY_CHANNEL": bad}}, open(m, "w"))
        w = start(m)
        r, _ = w.call({"cmd": "create", "typeId": "CRF_CENTRY_CHANNEL", "params": {}, "temperatureK": T})
        check("a malformed %s refuses the create" % list(bad)[-1], r.get("ok") is False and list(bad)[-1] in r.get("error", ""), str(r))
        w.close()
    log.close()

    log_text = open(os.path.join(tmp, "worker.log")).read()
    check("the log names the unbound slot", "'crf_fake_unbound'" in log_text)
    check("... a name after the temperature list takes its default, not the temperature",
          "Cj=1e-12(default)" in log_text and "(temperature)" not in log_text)
    check("... a celsius argument takes the device temperature in Celsius, and its own default as written",
          "Go=76.85(celsius)" in log_text and log_text.count("Cj=1e-12(default)") >= 2)
    print("%d check(s) failed" % len(failures) if failures else "all checks passed")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
