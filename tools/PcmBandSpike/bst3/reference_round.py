# BST-3 Part A: the 3D reference for a ROUND backside via — PCM-7 Part A's backside loop (tools/PcmBandSpike/pcm7) with the
# 60 µm square replaced by a true cylinder of 60 µm diameter (a Cylinder object, so Palace meshes the circle, not a K-gon).
#
#   circuitrf new workspace <ws> --tech mmic-GaAs_2LM_100um
#   (add {"Name": "PEC", "Sigma20": 0} to <ws>/tech/*.ctech's Materials: the perfect via of the differential run)
#   Q=Standard python3 reference_round.py <ws>
#   circuitrf em <ws>/round_gold/3d/round_gold.c3d     (and round_pec; one at a time)
#   python3 ../pcm7/zin.py "<ws>/results/round_gold Ref.palace.s1p" "<ws>/results/round_pec Ref.palace.s1p"
import json, os, sys
ws = sys.argv[1]
um = 1000

def box(name, mat, x0, y0, z0, sx, sy, sz, role=None):
    o = {"$type": "Box", "Name": name, "Material": mat, "Min": [round(x0*um), round(y0*um), round(z0*um)], "Size": [round(sx*um), round(sy*um), round(sz*um)]}
    if role: o["Role"] = role
    return o

def sheet(name, z, x0, y0, x1, y1, t=3):
    return {"$type": "Sheet", "Name": name, "Material": "Gold", "Plane": "XY", "Offset": z*um,
            "Rect": {"Min": [x0*um, y0*um], "Size": [(x1-x0)*um, (y1-y0)*um]}, "ThicknessUm": t}

def seg(a, b, n):
    return {"StartExpr": str(a), "StopExpr": str(b), "StepExpr": "", "NumPoints": n, "Mode": "PointCount",
            "Kind": "Linear", "StartUnit": "GHz", "StopUnit": "GHz", "StepUnit": "GHz"}

def doc(objects, ports, quality):
    pad = lambda p, b: {"PaddingUm": p, "Boundary": b}
    setup = {"FormatVersion": 1, "Name": "Ref", "Frequency": seg(1, 1, 1), "AdditionalFrequencies": [seg(10, 30, 3)],
             "Solver3D": "Palace",
             "AirBox": {"XMin": pad(0, "Absorbing"), "XMax": pad(0, "Absorbing"), "YMin": pad(0, "Absorbing"),
                        "YMax": pad(0, "Absorbing"), "ZMin": pad(0, "Pec"), "ZMax": pad(400, "Absorbing")},
             "Palace": {"Quality": quality}}
    return {"FormatVersion": 1, "DbuPerMicron": 1000, "DisplayUnit": "Um", "SnapDbu": 1000,
            "Objects": objects, "Variables": [], "Ports": ports, "Setups": [setup], "ActiveSetup": "Ref"}

def port(num, x, y0, y1, z0, z1):
    return {"Number": num, "Name": f"P{num}", "Kind": "Lumped", "Plane": "YZ", "Offset": x*um,
            "Rect": {"Min": [y0*um, z0*um], "Size": [(y1-y0)*um, (z1-z0)*um]}, "Z0": "50"}

def fixture(viamat, quality):
    margin, L, W = 400, 130, 100
    via = {"$type": "Cylinder", "Name": "via", "Material": viamat, "Base": [80*um, 0, 0], "Axis": "Z",
           "Length": 100*um, "Radius": 30*um, "Role": "Conductor"}
    if viamat == "control":   # PCM-7's control: the loop closed by a 2 µm gold sheet across the far edge, no via
        via = box("wall", "Gold", 128, -50, 0, 2, 100, 100, "Conductor")
    objs = [sheet("pad", 100, 0, -50, 130, 50), via]
    sub = box("sub", "GaAs", -margin, -W/2-margin, 0, L+2*margin, W+2*margin, 100)
    return doc([sub] + objs, [port(1, 1, -50, 50, 0, 100)], quality)

for viamat in os.environ.get("VIAS", "Gold,PEC").split(","):
    q = os.environ.get("Q", "Standard")
    cell = f"round{os.environ.get('SUFFIX', '')}_{viamat.lower()}"
    d = os.path.join(ws, cell, "3d"); os.makedirs(d, exist_ok=True)
    open(os.path.join(d, cell + ".c3d"), "w").write(json.dumps(fixture(viamat, q), indent=1))
    if not os.path.exists(os.path.join(ws, cell, ".ccell")):
        open(os.path.join(ws, cell, ".ccell"), "w").write(json.dumps({"FormatVersion": 1, "Parameters": [], "IsTestBench": False, "Terminals": [], "NumPorts": 0}))
print("ok")
