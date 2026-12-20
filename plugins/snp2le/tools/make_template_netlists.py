# Writes the snp2le structure templates as .cnl blocks (see ../templates/README.md).
# Usage: python3 make_template_netlists.py <out-dir>
"""Writes one .cnl `define` per snp2le structure variant, for drawing into template .csch files.
Every element's value is a variable named after snp2le's element name; mutual coupling k is a
variable k_<La>_<Lb>, and the Mutual's M is k*sqrt(La*Lb)."""
import os, sys

OUT = sys.argv[1]
os.makedirs(OUT, exist_ok=True)
DEF = {"R": 1.0, "L": 1e-9, "C": 100e-15}
UNIT = {"R": "R", "L": "L", "C": "C"}


class T:
    def __init__(self, name, ports):
        self.name, self.ports, self.els, self.ks = name, ports, [], []

    def add(self, kind, name, a, b, value=None):
        self.els.append((kind, name, a, b, DEF[kind] if value is None else value))

    def k(self, la, lb, value=0.5):
        self.ks.append((la, lb, value))

    def text(self, note):
        lines = [f"; snp2le structure template: {note}",
                 "; each element's value is the variable named after it; the plugin sets them",
                 f"define {self.name} ( {' '.join(self.ports)} )"]
        for kind, name, _, _, v in self.els:
            lines.append(f"  {name} = {v:g}")
        for la, lb, v in self.ks:
            lines.append(f"  k_{la}_{lb} = {v:g}")
        for kind, name, a, b, _ in self.els:
            lines.append(f"  {kind}:{name}  {a} {b}  {UNIT[kind]}={name}")
        for la, lb, _ in self.ks:
            lines.append(f'  Mutual:K_{la}_{lb}  Inductor1="{la}" Inductor2="{lb}" M=k_{la}_{lb}*sqrt({la}*{lb})')
        lines.append(f"end {self.name}")
        return "\n".join(lines) + "\n"


def write(file, t, note):
    with open(os.path.join(OUT, file + ".cnl"), "w") as f:
        f.write(t.text(note))


# inductor-pi
t = T("inductor_pi", ["p1", "p2"])
t.add("L", "Ls", "p1", "n_s"); t.add("R", "Rs", "n_s", "p2")
for i, p in ((1, "p1"), (2, "p2")):
    t.add("C", f"C{i}", p, f"n_sh{i}"); t.add("R", f"R{i}", f"n_sh{i}", "0", 10.0)
write("inductor-pi", t, "inductor-pi")

# mim-cap
t = T("mim_cap", ["p1", "p2"])
t.add("C", "Cs", "p1", "n1", 1e-12); t.add("L", "Ls", "n1", "n2", 10e-12); t.add("R", "Rs", "n2", "p2", 0.5)
t.add("C", "C1", "p1", "0", 20e-15); t.add("C", "C2", "p2", "0", 20e-15)
write("mim-cap", t, "mim-cap")

# balun
t = T("balun", ["p1", "p2", "p3", "p4"])
t.add("R", "Rp1", "p1", "n5"); t.add("L", "L5", "n5", "cp"); t.add("L", "L7", "cp", "n4"); t.add("R", "Rp2", "n4", "p2")
t.add("R", "Rs1", "p3", "n7"); t.add("L", "L8", "n7", "cs"); t.add("L", "L9", "cs", "n8"); t.add("R", "Rs2", "n8", "p4")
t.k("L5", "L9", 0.7); t.k("L7", "L8", 0.7)
write("balun", t, "balun")

# wilkinson (quadrature)
t = T("wilkinson", ["p1", "p2", "p3"])
t.add("L", "L1", "p1", "0"); t.add("C", "C1t", "p1", "nA"); t.add("C", "C1b", "p1", "nB")
t.add("R", "Rint", "nA", "iso", 50.0); t.add("L", "Lint", "iso", "nB")
t.add("C", "C2a", "nA", "nT"); t.add("L", "L2", "nT", "0"); t.add("C", "C2b", "nT", "p2")
t.add("C", "C3a", "nB", "0"); t.add("L", "L3", "nB", "p3"); t.add("C", "C3b", "p3", "0")
write("wilkinson", t, "wilkinson (quadrature)")

# wilkinson-inphase, with and without the isolation resistor
t = T("wilkinson_inphase", ["p1", "p2", "p3"])
for p in ("p2", "p3"):
    t.add("C", f"Cin_{p}", "p1", "0"); t.add("L", f"L_{p}", "p1", p); t.add("C", f"Cout_{p}", p, "0")
t.add("R", "Riso", "p2", "p3", 100.0)
write("wilkinson-inphase", t, "wilkinson-inphase")

# branchline: arm loss on series arms, shunt arms, both, or neither (then Rloop breaks the L loop)
ARMS = (("p1", "p2", "se"), ("p4", "p3", "se"), ("p1", "p4", "sh"), ("p2", "p3", "sh"))
for variant, lossy in (("", {"se", "sh"}), ("_lossless", set())):
    t = T("branchline", ["p1", "p2", "p3", "p4"])
    for i, (a, b, tag) in enumerate(ARMS):
        if tag in lossy:
            t.add("L", f"L{i}", a, f"n{i}"); t.add("R", f"R{i}", f"n{i}", b, 0.5)
        elif not lossy and i == 0:
            t.add("L", f"L{i}", a, "n0"); t.add("R", "Rloop", "n0", b, 1e-6)
        else:
            t.add("L", f"L{i}", a, b)
    for i, p in enumerate(("p1", "p2", "p3", "p4"), 1):
        t.add("C", f"C{i}", p, "0")
    write(f"branchline{variant}", t, "branchline" + variant.replace("_", ", "))

# tline-rlgc, 2 stages (covers 1: the second stage's series parts become wires, its shunt parts go)
for n in (2,):
    t = T("tline_rlgc", ["p1", "p2"])
    prev = "p1"
    for i in range(n):
        out = "p2" if i == n - 1 else f"n{i+1}"
        t.add("L", f"Ls{i+1}", prev, f"s{i+1}"); t.add("R", f"Rs{i+1}", f"s{i+1}", out, 0.1)
        t.add("C", f"Csh{i+1}", out, "0"); t.add("R", f"Rsh{i+1}", out, "0", 1e6)
        prev = out
    write("tline-rlgc", t, "tline-rlgc")


def coil_cell(t, sfx, a, b, skins):
    t.add("R", f"Rs{sfx}", a, f"a{sfx}"); t.add("L", f"Ls{sfx}", f"a{sfx}", f"b{sfx}")
    n1 = f"d{sfx}" if skins == 2 else b
    t.add("R", f"Rskin1{sfx}", f"b{sfx}", n1); t.add("L", f"Lskin1{sfx}", f"b{sfx}", n1)
    if skins == 2:
        t.add("R", f"Rskin2{sfx}", f"d{sfx}", b); t.add("L", f"Lskin2{sfx}", f"d{sfx}", b)


def substrate(t, sfx, node, k):
    t.add("C", f"Cox{sfx}", node, f"s{k}"); t.add("R", f"Rsi{sfx}", f"s{k}", "0", 100.0); t.add("C", f"Csi{sfx}", f"s{k}", "0", 10e-15)


# inductor-wideband: one segment with every optional element (second skin section, substrate coupling)
for n in (1,):
    for skins in (2,):
        for coup in (True,):
            t = T("inductor_wideband", ["p1", "p2"])
            node = lambda k: "p1" if k == 0 else "p2" if k == n else f"c{k}"
            for k in range(n):
                coil_cell(t, f"_{k+1}" if n > 1 else "", node(k), node(k + 1), skins)
            t.add("C", "Cs", "p1", "p2", 10e-15)
            for k in range(n + 1):
                substrate(t, str(k + 1) if n == 1 else f"_n{k}", node(k), k)
            if coup:
                t.add("R", "Rsub12", "s0", f"s{n}", 1000.0); t.add("C", "Csub12", "s0", f"s{n}", 1e-15)
            write("inductor-wideband", t, "inductor-wideband, one segment, every optional element")

# inductor-ct: segments 1..3 per half, one or two skin sections. Ports are named by role; the plugin
# numbers them in the file's port order, which the fit reports (the centre tap may be any port).
for n in (1,):
    for skins in (2,):
        t = T("inductor_ct", ["end1", "end2", "tap"])
        node = lambda k: "end1" if k == 0 else "end2" if k == 2 * n else "m" if k == n else f"c{k}"
        cell = lambda h, i: f"_h{h}" + (f"_{i+1}" if n > 1 else "")
        for h in (1, 2):
            for i in range(n):
                b = (h - 1) * n + i
                coil_cell(t, cell(h, i), node(b), node(b + 1), skins)
        for i in range(n):
            for j in range(n):
                t.k(f"Ls{cell(1, i)}", f"Ls{cell(2, j)}", 0.5 / n)
        t.add("C", "Cs", "end1", "end2", 10e-15); t.add("R", "Rct", "m", "tap", 0.5)
        for k in range(2 * n + 1):
            sfx = {0: "1", n: "ct", 2 * n: "2"}[k] if n == 1 else f"_n{k}"
            substrate(t, sfx, node(k), k)
        write("inductor-ct", t, "inductor-ct, one segment per half, every optional element")
