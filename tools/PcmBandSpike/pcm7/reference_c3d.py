# PCM-7 Part A: the 3D reference models, written to match tools/PcmBandSpike/Pcm7.cs's planar fixtures.
#
#   circuitrf new workspace <ws> --tech mmic-GaAs_2LM_100um
#   (add {"Name": "PEC", "Sigma20": 0} to <ws>/tech/*.ctech's Materials: the perfect via of the differential run)
#   Q=Accurate python3 reference_c3d.py <ws> [backside,fence,post,control]
#   circuitrf em <ws>/<fixture>_gold/3d/<fixture>_gold.c3d     (and _pec; one at a time)
#   python3 zin.py "<ws>/results/<fixture>_gold Ref.palace.s1p" "<ws>/results/<fixture>_pec Ref.palace.s1p"
#
# The port is a full-height lumped sheet at x = 1 µm, the planar port strip's centre. GAP=5 instead makes it a perfect strip
# with a 5 µm lumped gap at its foot (measured on the control and NOT used: see RESOLVED §PCM-7).
import json, os, sys
ws = sys.argv[1]
um = 1000  # DBU per micron

def box(name, mat, x0, y0, z0, sx, sy, sz, role=None):
    o = {"$type": "Box", "Name": name, "Material": mat, "Min": [round(x0*um), round(y0*um), round(z0*um)], "Size": [round(sx*um), round(sy*um), round(sz*um)]}
    if role: o["Role"] = role
    return o

def sheet(name, z, x0, y0, x1, y1, t=3):
    return {"$type": "Sheet", "Name": name, "Material": "Gold", "Plane": "XY", "Offset": z*um,
            "Rect": {"Min": [x0*um, y0*um], "Size": [(x1-x0)*um, (y1-y0)*um]}, "ThicknessUm": t}

def freq():
    seg = lambda a, b, n: {"StartExpr": str(a), "StopExpr": str(b), "StepExpr": "", "NumPoints": n, "Mode": "PointCount",
                           "Kind": "Linear", "StartUnit": "GHz", "StopUnit": "GHz", "StepUnit": "GHz"}
    return seg(1, 5, 2), [seg(10, 20, 2), seg(40, 40, 1)]

def doc(objects, ports, extent, quality):
    f, extra = freq()
    pad = lambda p, b: {"PaddingUm": p, "Boundary": b}
    setup = {"FormatVersion": 1, "Name": "Ref", "Frequency": f, "AdditionalFrequencies": extra, "Solver3D": "Palace",
             "AirBox": {"XMin": pad(0, "Absorbing"), "XMax": pad(0, "Absorbing"), "YMin": pad(0, "Absorbing"),
                        "YMax": pad(0, "Absorbing"), "ZMin": pad(0, "Pec"), "ZMax": pad(400, "Absorbing")},
             "Palace": {"Quality": quality}}
    return {"FormatVersion": 1, "DbuPerMicron": 1000, "DisplayUnit": "Um", "SnapDbu": 1000,
            "Objects": objects, "Variables": [], "Ports": ports,
            "Setups": [doc_setup for doc_setup in [setup]], "ActiveSetup": "Ref"}

def port(num, x, y0, y1, z0, z1):
    # The planar port is a perfect-conductor strip x 0..2 µm from the ground to the pad with a gap at its foot; here the
    # strip is a PEC box from GAP up, and the lumped port is the GAP-tall sheet under it.
    return {"Number": num, "Name": f"P{num}", "Kind": "Lumped", "Plane": "YZ", "Offset": x*um,
            "Rect": {"Min": [y0*um, z0*um], "Size": [(y1-y0)*um, (z1-z0)*um]}, "Z0": "50"}

def fixture(name, viamat, quality):
    margin = 400
    if name == "backside":
        L, W = 130, 100
        objs = [sheet("pad", 100, 0, -50, 130, 50), box("via", viamat, 50, -30, 0, 60, 60, 100, "Conductor")]
        ports = [port(1, 1, -50, 50, 0, 100)]
    elif name == "fence":
        L, W = 520, 100
        objs = [sheet("pad", 100, 0, -50, 520, 50)] + [box(f"via{k}", viamat, 50+100*k, -30, 0, 60, 60, 100, "Conductor") for k in range(5)]
        ports = [port(1, 1, -50, 50, 0, 100)]
    elif name == "control":
        L, W = 130, 100
        objs = [sheet("pad", 100, 0, -50, 130, 50), box("wall", viamat, 128, -50, 0, 2, 100, 100, "Conductor")]
        ports = [port(1, 1, -50, 50, 0, 100)]
    elif name == "post":
        L, W = 120, 20
        objs = [sheet("m1", 100, 0, -10, 60, 10), sheet("m2", 103, 46, -10, 120, 10),
                box("post", viamat, 50, -3, 100, 6, 6, 3, "Conductor"),
                box("ret", "PEC", 118, -10, 0, 2, 20, 103, "Conductor")]
        ports = [port(1, 1, -10, 10, 0, 100)]
    gap = float(__import__("os").environ.get("GAP", "0"))
    if gap > 0: ports = [dict(p, Rect={"Min": [p["Rect"]["Min"][0], 0], "Size": [p["Rect"]["Size"][0], round(gap*um)]}) for p in ports]
    for p in (ports if gap > 0 else []):
        y0 = p["Rect"]["Min"][0] / um; wy = p["Rect"]["Size"][0] / um
        objs.append(box(f"feed{p['Number']}", "PEC", 0, y0, gap, 2, wy, 100 - gap, "Conductor"))
    sub = box("sub", "GaAs", -margin, -W/2-margin, 0, L+2*margin, W+2*margin, 100)
    return doc([sub] + objs, ports, None, quality)

for name in (sys.argv[2].split(",") if len(sys.argv) > 2 else ["backside", "fence", "post", "control"]):
    for viamat in ["Gold", "PEC"]:
        q = os.environ.get("Q", "Standard")
        cell = f"{name}_{viamat.lower()}"
        d = os.path.join(ws, cell, "3d"); os.makedirs(d, exist_ok=True)
        open(os.path.join(d, cell + ".c3d"), "w").write(json.dumps(fixture(name, viamat, q), indent=1))
        if not os.path.exists(os.path.join(ws, cell, ".ccell")):
            open(os.path.join(ws, cell, ".ccell"), "w").write(json.dumps({"FormatVersion": 1, "Parameters": [], "IsTestBench": False, "Terminals": [], "NumPorts": 0}))
print("ok")
