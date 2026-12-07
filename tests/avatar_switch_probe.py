"""Isolated avatar hot-swap probe: drives heartlink.run with the real Commands
queue and a synthetic replay camera, then issues a live avatar switch."""
import sys
import threading
import time
from pathlib import Path

import cv2
import numpy as np

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "engine"))
sys.path.insert(0, str(ROOT / "tests"))

import heartlink
from portal_worker import Commands, CONTROLS
from verify_heartlink import replay_factory

source = Path(sys.argv[1]).resolve()
rc3 = Path(sys.argv[2]).resolve()
avatar0 = Path(sys.argv[3]).resolve()
avatar1 = Path(sys.argv[4]).resolve()
target_path = Path(sys.argv[5]).resolve()

photo = cv2.imdecode(np.fromfile(target_path, dtype=np.uint8), cv2.IMREAD_COLOR)
target = np.full((720, 1280, 3), 110, np.uint8)
target[40:680, 320:960] = cv2.resize(photo, (640, 640))

from types import SimpleNamespace
opts = SimpleNamespace(mode="replace", source=source, rc3=rc3, avatar=avatar0,
                       device="cam-" + "0" * 24, backend="auto",
                       width=1280, height=720, fps=60, gpen=70,
                       protocol_version=2, shm_name=None, shm_mutex=None,
                       shm_bytes=0, no_shm=True, session_dir=None)

# Bridge spawns commands.read() itself; PeekNamedPipe only works on a real
# pipe, so stub the reader — feed() bypasses it via parse() + pending.
commands = Commands(tuple("look_" + k for k in heartlink.APPEARANCE) +
                    tuple("eye_fx_" + k for k in heartlink.OCULAR))
commands.read = lambda: None

sent = [0]
events = []


def send(kind, rev, payload):
    if kind in (1, 6, 7):
        sent[0] += 1


def event(kind, revision, payload):
    if kind == 2:
        events.append(payload.get("state"))
    if kind == 8:
        print("ACK", payload, flush=True)


def run():
    try:
        heartlink.run(opts, commands, CONTROLS, send, event,
                      replay_factory(target, None, None, None, 400.0))
    except Exception as exc:
        print("RUN FAILED:", repr(exc), flush=True)


threading.Thread(target=run, daemon=True).start()

# wait for frames
start = time.perf_counter()
while sent[0] < 30 and time.perf_counter() - start < 60:
    time.sleep(0.2)
print("frames flowing:", sent[0], "elapsed", time.perf_counter() - start, flush=True)

# issue the avatar switch
import json
cmd = {"revision": 2, "kind": "barrier",
       "geometry": {k: 0 for k in CONTROLS},
       "avatar": str(avatar1), "avatar_generation": 2}
sys_stdin_cmd = json.dumps(cmd)
commands_lines = [sys_stdin_cmd]


def feed(line):
    # feed via the same path read() uses: parse + queue + current, exactly
    # what Commands.read does under the lock.
    command = commands.parse(line)
    with commands.lock:
        commands.last_cmd_rev = command["revision"]
        if command["kind"] == "soft" and commands.pending and \
                commands.pending[-1]["kind"] == "soft":
            commands.pending[-1] = command
        else:
            commands.pending.append(command)
        values = command["geometry"]
        commands.current = (command["revision"],
                            values if commands.extended else
                            {k: v / 100 for k, v in values.items() if v})


def do_switch(path, rev, gen, label, timeout=45):
    cmd = {"revision": rev, "kind": "barrier",
           "geometry": {k: 0 for k in CONTROLS},
           "avatar": str(path), "avatar_generation": gen}
    feed(json.dumps(cmd))
    pre = sent[0]
    start = time.perf_counter()
    while time.perf_counter() - start < timeout:
        if sent[0] > pre + 5:
            print("%s completed in %.2f s" % (label, time.perf_counter() - start), flush=True)
            return True
        time.sleep(0.2)
    print("%s TIMED OUT" % label, flush=True)
    return False


do_switch(avatar1, 2, 2, "switch1 art0->art1")
time.sleep(2)

# replicate the real sequence: missing-file reject, blank-image reject, recovery
do_switch(Path("no_such_avatar.png"), 3, 3, "reject1 missing", timeout=8)
do_switch(ROOT / "tests" / "generated" / "blank.png", 4, 4, "reject2 blank", timeout=8)
time.sleep(1)
do_switch(avatar0, 5, 5, "recovery art0", timeout=45)
time.sleep(2)

# rapid successive switches like the test's final leg
do_switch(avatar1, 6, 6, "rapid art0->art1", timeout=45)
do_switch(avatar0, 7, 7, "rapid art1->art0", timeout=45)
commands.stop.set()
time.sleep(0.5)
print("events tail:", events[-10:], flush=True)
