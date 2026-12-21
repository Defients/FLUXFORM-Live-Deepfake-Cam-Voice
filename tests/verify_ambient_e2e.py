"""End-to-end smoke: real voxtrix-host + real worker, ambient plumbing."""
import json, subprocess, sys, threading, time

HOST = r"dist\HEARTLINK\FLUXFORM\voxtrix\host\voxtrix-host.exe"
PY = r"dist\HEARTLINK\FLUXFORM\voxtrix\runtime\python.exe"
WORKER = r"dist\HEARTLINK\FLUXFORM\voxtrix\worker\rvc_worker.py"
CORE = r"dist\HEARTLINK\FLUXFORM\voxtrix\worker\rvc_core"
MODEL = r"dist\HEARTLINK\FLUXFORM\voxtrix\voices\deffy\deffy.pth"
INDEX = r"dist\HEARTLINK\FLUXFORM\voxtrix\voices\deffy\deffy.index"

import os
for p in (HOST, PY, WORKER, CORE, MODEL):
    if not os.path.exists(p):
        print(json.dumps({"status": "error", "detail": "missing " + p})); sys.exit(1)
    # absolutize
proc = subprocess.Popen([os.path.abspath(HOST)], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                        stderr=subprocess.DEVNULL, text=True, bufsize=1)

lines = []
def reader():
    for line in proc.stdout:
        lines.append(line.strip())
threading.Thread(target=reader, daemon=True).start()

def cmd(obj, wait=10):
    # consume only lines emitted AFTER this command is written — telemetry
    # responses carry no cmd echo, so stale snapshots from earlier polls must
    # never satisfy a later request
    start_idx = len(lines)
    proc.stdin.write(json.dumps(obj) + "\n"); proc.stdin.flush()
    target = obj["cmd"]
    deadline = time.time() + wait
    while time.time() < deadline:
        for line in lines[start_idx:]:
            try:
                m = json.loads(line)
            except Exception:
                continue
            if m.get("cmd") == target and m.get("type") in ("ack", "error"):
                return m
            if target == "get_telemetry" and m.get("type") == "telemetry":
                return m
        time.sleep(0.1)
    return {"type": "timeout"}

result = {}
result["handshake"] = cmd({"cmd": "handshake", "protocol_version": 1}).get("ok") is True
result["configure"] = cmd({
    "cmd": "configure", "python": os.path.abspath(PY), "worker": os.path.abspath(WORKER),
    "core": os.path.abspath(CORE), "model": os.path.abspath(MODEL), "index": os.path.abspath(INDEX),
    "ambient_passthrough": True}).get("ok") is True
result["start"] = cmd({"cmd": "start", "synthetic": True}, wait=30).get("ok") is True

# wait for neural ready, then probe telemetry
ready = False
deadline = time.time() + 420
while time.time() < deadline:
    t = cmd({"cmd": "get_telemetry"}, wait=5)
    if t.get("type") == "telemetry":
        n = t.get("neural", {})
        if n.get("state_text") == "ready":
            ready = True
            break
        if n.get("state_text") == "failed":
            break
    time.sleep(2)
result["neural_ready"] = ready

if ready:
    time.sleep(4)
    tel = cmd({"cmd": "get_telemetry"}, wait=5).copy()
    n = tel.get("neural", {})
    result["ambient_fields_present"] = all(k in n for k in
        ("ambient_enabled", "ambient_open", "ambient_prob", "ambient_passed_blocks"))
    result["ambient_enabled_true"] = n.get("ambient_enabled") is True
    # the synthetic driver feeds a voice-like tone: the gate must NOT open —
    # the important negative proof that voice never leaks through the feature
    result["ambient_closed_on_voice"] = n.get("ambient_open") is False
    result["ambient_prob_voice_high"] = (n.get("ambient_prob") or 0) > 0.5
    result["converting"] = (n.get("converted_blocks") or 0) > 0
    # live toggle off/on round trip
    result["set_voice_off"] = cmd({"cmd": "set_voice", "ambient_passthrough": False}).get("ok") is True
    time.sleep(1)
    tel2 = cmd({"cmd": "get_telemetry"}, wait=5)
    result["toggle_off_reflects"] = tel2.get("neural", {}).get("ambient_enabled") is False
    result["set_voice_on"] = cmd({"cmd": "set_voice", "ambient_passthrough": True}).get("ok") is True

cmd({"cmd": "stop"}, wait=15)
cmd({"cmd": "shutdown"}, wait=5)
try:
    proc.terminate()
except Exception:
    pass
result["status"] = "pass" if all(v for k, v in result.items() if k != "status") else "fail"
print(json.dumps(result, indent=2))
sys.exit(0 if result["status"] == "pass" else 1)
