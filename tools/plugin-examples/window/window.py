"""A `window` plugin with no real window: after hello it stages a .cnl, sends `placed` under an id of its own, waits for
circuitRF's placedReply, and exits. Started with `stay`, it stays until circuitRF says `bye` instead. Started with
`reload`, it is a live preview instead: it stages a.clay and opens it, rewrites it, and opens it again with `reload`.
Started with `crash`, it writes three lines to stderr after hello and exits with code 3. Started with `slow`, it takes 2 s to
answer hello. Started with `progress`, it says what it is doing before hello, and that it is ready 2 s after.

A real window plugin draws its own window here and sends `placed`, `host` and `open` whenever its user asks.

It speaks the plugin frame on stdin/stdout by itself - no helper package:

    [uint32 jsonLen][uint32 binLen][json bytes][binLen bytes of int64], little-endian
"""
import json
import os
import struct
import sys
import time

NETLIST = """Port:P1 in 0 Num=1 Z=50 Ohm
Port:P2 out 0 Num=2 Z=50 Ohm
R:R1 in out R=8.56 Ohm
R:R2 out 0 R=292 Ohm
analysis SP1 type=sparam start=1 stop=6 npts=11 Unit=GHz
"""

# The preview's layout: one rectangle, whose width is the "parameter" the reload mode edits.
CLAY = """{"FormatVersion": 1, "DbuPerMicron": 1000, "Shapes": [
  {"$type": "Rect", "X1": 0, "Y1": 0, "X2": %d, "Y2": 10000, "Layer": {"Layer": 1, "Datatype": 0}}]}
"""


def read_exact(n):
    buf = b""
    while len(buf) < n:
        chunk = sys.stdin.buffer.read(n - len(buf))
        if not chunk:
            return None
        buf += chunk
    return buf


def read_message():
    head = read_exact(8)
    if head is None:
        return None
    json_len, bin_len = struct.unpack("<II", head)
    body = read_exact(json_len)
    if bin_len:
        read_exact(bin_len)
    return json.loads(body.decode("utf-8"))


def send(message):
    data = json.dumps(message).encode("utf-8")
    sys.stdout.buffer.write(struct.pack("<II", len(data), 0) + data)
    sys.stdout.buffer.flush()


def write_atomically(path, text):
    """Beside it, then renamed over it: circuitRF never reads half a file."""
    with open(path + ".tmp", "w", encoding="utf-8") as f:
        f.write(text)
    os.replace(path + ".tmp", path)


def reply_to(kind, message_id):
    """circuitRF's answer to one of our messages, or None once it says bye."""
    while True:
        msg = read_message()
        if msg is None or msg.get("type") == "bye":
            return None
        if msg.get("type") == kind and msg.get("id") == message_id:
            return msg


def preview(staging):
    """Open a staged layout, edit it, and show the edit in the same tab. An older circuitRF does not read an open
    document again and says nothing of `reloaded`: stage a fresh name then."""
    path = os.path.join(staging, "a.clay")
    write_atomically(path, CLAY % 10000)
    send({"type": "open", "id": 1, "path": "a.clay"})
    print("open: %s" % json.dumps(reply_to("openReply", 1)), file=sys.stderr)
    write_atomically(path, CLAY % 20000)
    send({"type": "open", "id": 2, "path": "a.clay", "reload": True, "focus": False})
    print("reload: %s" % json.dumps(reply_to("openReply", 2)), file=sys.stderr)


def main():
    stay = "stay" in sys.argv[1:]
    hello = read_message()
    if hello is None or hello.get("type") != "hello":
        return
    if "progress" in sys.argv[1:]:
        send({"type": "progress", "id": 1, "text": "Opening the window"})
    if "slow" in sys.argv[1:]:
        time.sleep(2)
    send({"type": "hello", "apiVersion": 1})
    if "progress" in sys.argv[1:]:
        time.sleep(2)
        send({"type": "progress", "id": 1, "fraction": 1})
    if "reload" in sys.argv[1:]:
        preview(hello["staging"])
        return
    if "crash" in sys.argv[1:]:
        for n in (1, 2, 3):
            print("crash line %d" % n, file=sys.stderr)
        sys.exit(3)
    with open(os.path.join(hello["staging"], "attenuator.cnl"), "w", encoding="utf-8") as f:
        f.write(NETLIST)
    # The id is this plugin's own; circuitRF answers placedReply with the same one.
    send({"type": "placed", "id": 1, "cells": [{"name": "attenuator", "files": ["attenuator.cnl"]}]})
    while True:
        msg = read_message()
        if msg is None or msg.get("type") == "bye":
            return
        if msg.get("type") == "placedReply" and msg.get("id") == 1:
            print("placed: %s" % json.dumps(msg), file=sys.stderr)
            if not stay:
                return


if __name__ == "__main__":
    main()
