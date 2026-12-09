"""Protocol-level packaged VOXTRIX validation.

Uses only files beneath an extracted FLUXFORM tree.  The RVC model and index are
explicitly supplied user data and are never read from the shipped payload.
"""
import argparse
import json
import os
import queue
import subprocess
import sys
import threading
import time
from datetime import datetime, timezone
from pathlib import Path


def utcnow():
    return datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def progress(message):
    print("[voice-progress " + utcnow() + "] " + message, flush=True)


def sha256(path):
    import hashlib
    h = hashlib.sha256()
    with open(str(path), "rb") as handle:
        for block in iter(lambda: handle.read(1 << 20), b""):
            h.update(block)
    return h.hexdigest()


class Host:
    def __init__(self, exe):
        env = os.environ.copy()
        for key in ("PYTHONHOME", "PYTHONPATH", "VIRTUAL_ENV"):
            env.pop(key, None)
        self.started = time.time()
        self.stage = "host-launch"
        progress("launching host " + str(exe))
        self.proc = subprocess.Popen([str(exe)], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                     stderr=subprocess.STDOUT, text=True, bufsize=1, env=env)
        self.messages = queue.Queue()
        self.thread = threading.Thread(target=self._read, daemon=True)
        self.thread.start()
        self.stage = "host-handshake"
        hello = self.wait_type("hello", 10)
        progress("host handshake received")
        if hello.get("protocol_version") != 1:
            raise RuntimeError("unexpected host protocol: " + json.dumps(hello))

    def _read(self):
        for line in self.proc.stdout:
            try:
                self.messages.put(json.loads(line))
            except Exception:
                self.messages.put({"type": "malformed", "line": line})

    def send(self, obj):
        self.proc.stdin.write(json.dumps(obj, separators=(",", ":")) + "\n")
        self.proc.stdin.flush()

    def wait_type(self, message_type, timeout):
        return self.wait(lambda msg: msg.get("type") == message_type, timeout)

    def wait(self, pred, timeout):
        deadline = time.time() + timeout
        held = []
        try:
            while time.time() < deadline:
                if self.proc.poll() is not None:
                    raise RuntimeError("host exited with code %s" % self.proc.returncode)
                try:
                    msg = self.messages.get(timeout=min(1.0, max(0.1, deadline - time.time())))
                except queue.Empty:
                    continue
                if pred(msg):
                    return msg
                held.append(msg)
        finally:
            for msg in held:
                self.messages.put(msg)
        elapsed = time.time() - self.started
        raise TimeoutError("timed out waiting for host response; stage=%s elapsed=%.1fs host_rc=%s" %
                           (self.stage, elapsed, self.proc.poll()))

    def command(self, obj, timeout=30):
        cmd = obj["cmd"]
        self.stage = "command-" + cmd
        progress("sending " + cmd)
        self.send(obj)
        msg = self.wait(lambda m: m.get("cmd") == cmd and m.get("type") in ("ack", "error"), timeout)
        if msg.get("type") == "error" or not msg.get("ok", True):
            raise RuntimeError("%s failed: %s" % (cmd, msg.get("message", msg)))
        return msg

    def telemetry(self, timeout=10):
        self.send({"cmd": "get_telemetry"})
        return self.wait(lambda m: m.get("type") == "telemetry", timeout)

    def close(self):
        try:
            self.command({"cmd": "shutdown"}, 5)
        except Exception:
            pass
        try:
            self.proc.wait(timeout=5)
        except Exception:
            self.proc.kill()


def payload_probe(root):
    payload = root / "FLUXFORM" / "voxtrix"
    paths = {
        "root": payload,
        "host": payload / "host" / "voxtrix-host.exe",
        "python": payload / "runtime" / "python.exe",
        "worker": payload / "worker" / "rvc_worker.py",
        "core": payload / "worker" / "rvc_core",
        "model_security": payload / "worker" / "model_security.py",
        "hubert": payload / "worker" / "rvc_core" / "assets" / "hubert_base" / "pytorch_model.bin",
        "rmvpe": payload / "worker" / "rvc_core" / "assets" / "rmvpe" / "rmvpe.pt",
        "default_voice_model": payload / "voices" / "deffy" / "deffy.pth",
        "default_voice_index": payload / "voices" / "deffy" / "deffy.index",
        "addon": payload / "addon.json",
    }
    optional = {"default_voice_model", "default_voice_index"}
    missing = [name for name, path in paths.items() if name not in optional and not path.exists()]
    result = {"paths": {name: str(path) for name, path in paths.items()}, "missing": missing,
              "default_voice": {"model": paths["default_voice_model"].is_file(),
                                 "index": paths["default_voice_index"].is_file()}}
    if missing:
        result["error"] = "incomplete VOXTRIX add-on payload: " + ", ".join(missing)
        return result
    addon = json.loads(paths["addon"].read_text(encoding="utf-8"))
    result["addon"] = addon
    env = os.environ.copy()
    for key in ("PYTHONHOME", "PYTHONPATH", "VIRTUAL_ENV"):
        env.pop(key, None)
    code = ("import sys,pathlib,torch,torchaudio,librosa,faiss,soundfile,transformers;"
            "root=pathlib.Path(sys.executable).resolve().parent;"
            "print('prefix='+str(pathlib.Path(sys.prefix).resolve()));"
            "print('base_prefix='+str(pathlib.Path(sys.base_prefix).resolve()));"
            "print('torch='+torch.__version__);print('cuda='+str(torch.cuda.is_available()))")
    proc = subprocess.run([str(paths["python"]), "-c", code], stdout=subprocess.PIPE,
                          stderr=subprocess.STDOUT, text=True, timeout=180, env=env)
    result["runtime_probe"] = {"returncode": proc.returncode, "output": proc.stdout.strip()}
    if proc.returncode != 0:
        result["error"] = "relocated Python import probe failed"
        return result
    values = {}
    for line in proc.stdout.splitlines():
        if "=" in line:
            key, value = line.split("=", 1)
            values[key] = value
    expected = str(paths["python"].parent.resolve())
    if values.get("prefix") != expected or values.get("base_prefix") != expected:
        result["error"] = "relocated Python prefix does not equal its packaged runtime root"
    return result


def run_case(root, paths, model, index, case, seconds, ready_timeout=900):
    host = Host(paths["host"])
    telemetry = None
    try:
        index_value = None
        index_rate = 0.0
        if case == "missing-index":
            index_value = str((root / "definitely-missing-user.index").resolve())
            index_rate = 0.75
        elif case == "valid-index":
            index_value = str(index)
            index_rate = 0.75
        cfg = {
            "cmd": "configure", "python": str(paths["python"]), "worker": str(paths["worker"]),
            "core": str(paths["core"]), "model": str(model), "index": index_value,
            "sample_rate": 48000, "block_ms": 130.0, "crossfade_ms": 80.0, "extra_ms": 2000.0,
            "pitch": 0.0, "formant": 0.0, "index_rate": index_rate, "rms_mix": 0.5,
            "threshold": -60.0, "f0_method": 0, "seed": 1337, "latency_blocks": 2,
        }
        host.command(cfg, 20)
        progress(case + ": configure acknowledged; starting synthetic audio")
        host.command({"cmd": "start", "synthetic": True, "input_device": None, "output_device": None}, 30)
        host.stage = "neural-readiness"
        progress(case + ": synthetic audio started; waiting for neural readiness")
        deadline = time.time() + ready_timeout
        ready = False
        while time.time() < deadline:
            telemetry = host.telemetry()
            state = telemetry.get("neural", {}).get("state_text")
            if state == "ready":
                ready = True
                progress(case + ": neural worker ready")
                break
            if state == "failed":
                break
            time.sleep(1.0)
        if not ready:
            return {"case": case, "status": "failed", "error": "neural worker did not become ready",
                    "last_telemetry": telemetry}
        first = host.telemetry()
        start_blocks = first.get("neural", {}).get("converted_blocks", 0)
        started = time.time()
        samples = []
        first_block_logged = False
        while time.time() - started < seconds:
            time.sleep(min(2.0, max(0.25, seconds - (time.time() - started))))
            telemetry = host.telemetry()
            if not first_block_logged and telemetry.get("neural", {}).get("converted_blocks", 0) > start_blocks:
                first_block_logged = True
                progress(case + ": first converted block observed")
            samples.append({"t": round(time.time() - started, 2),
                            "blocks": telemetry.get("neural", {}).get("converted_blocks", 0),
                            "infer_ms": telemetry.get("neural", {}).get("infer_ms"),
                            "underruns": telemetry.get("neural", {}).get("output_underruns", 0)})
        last = host.telemetry()
        end_blocks = last.get("neural", {}).get("converted_blocks", 0)
        progress(case + ": converted block delta before stop " + str(end_blocks - start_blocks))
        host.command({"cmd": "stop"}, 20)
        progress(case + ": stop acknowledged")
        expected_min = max(3, int(seconds / 0.130 * 0.55))
        converted = end_blocks - start_blocks
        ok = converted >= expected_min and last.get("neural", {}).get("state_text") == "ready"
        return {"case": case, "status": "passed" if ok else "failed", "seconds_requested": seconds,
                "converted_block_delta": converted, "minimum_expected_delta": expected_min,
                "infer_ms_final": last.get("neural", {}).get("infer_ms"),
                "worker_restarts": last.get("worker_restarts"),
                "output_underruns": last.get("neural", {}).get("output_underruns"),
                "samples": samples[-8:], "fail_closed": last.get("fail_closed"),
                "error": None if ok else "insufficient converted block progress"}
    except Exception as exc:
        return {"case": case, "status": "failed", "error": type(exc).__name__ + ": " + str(exc)}
    finally:
        host.close()


def worker_pids():
    command = "Get-CimInstance Win32_Process | Where-Object { $_.CommandLine -like '*rvc_worker.py*' } | Select-Object ProcessId,CommandLine | ConvertTo-Json -Compress"
    proc = subprocess.run(["powershell", "-NoProfile", "-Command", command], stdout=subprocess.PIPE,
                          stderr=subprocess.DEVNULL, text=True, timeout=20)
    if proc.returncode != 0 or not proc.stdout.strip():
        return []
    try:
        data = json.loads(proc.stdout)
    except Exception:
        return []
    if isinstance(data, dict):
        data = [data]
    return [int(row["ProcessId"]) for row in data if row.get("ProcessId")]


def run_failure_recovery(root, paths, model):
    host = Host(paths["host"])
    observations = []
    try:
        host.command({"cmd":"configure","python":str(paths["python"]),"worker":str(paths["worker"]),"core":str(paths["core"]),"model":str(model),"index":None,"sample_rate":48000,"block_ms":130.0,"crossfade_ms":80.0,"extra_ms":2000.0,"pitch":0.0,"formant":0.0,"index_rate":0.0,"rms_mix":0.5,"threshold":-60.0,"f0_method":0,"seed":1337,"latency_blocks":2},20)
        host.command({"cmd":"start","synthetic":True,"input_device":None,"output_device":None},30)
        deadline=time.time()+180
        while time.time()<deadline:
            telemetry=host.telemetry()
            if telemetry.get("neural",{}).get("state_text")=="ready": break
            time.sleep(1)
        else:
            return {"case":"failure-recovery","status":"failed","error":"initial neural readiness timeout"}
        initial=host.telemetry()
        pids=worker_pids()
        observations.append({"event":"worker-pids-before-kill","pids":pids})
        if not pids:
            return {"case":"failure-recovery","status":"failed","error":"could not identify rvc_worker.py child process","observations":observations}
        for pid in pids:
            subprocess.run(["taskkill","/PID",str(pid),"/F"],stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL,timeout=10)
        silence_samples=[]
        deadline=time.time()+90
        recovered=False
        restarts=initial.get("worker_restarts",0)
        while time.time()<deadline:
            telemetry=host.telemetry()
            restarts=max(restarts,telemetry.get("worker_restarts",0))
            if telemetry.get("neural",{}).get("state_text")!="ready":
                silence_samples.append(telemetry.get("output_rms_db"))
            if telemetry.get("neural",{}).get("state_text")=="ready" and telemetry.get("worker_restarts",0)>initial.get("worker_restarts",0):
                recovered=True
                final=telemetry
                break
            time.sleep(1)
        else:
            final=telemetry
        host.command({"cmd":"stop"},20)
        fail_closed_observed=not silence_samples or any(x is None or x < -70 for x in silence_samples)
        ok=recovered and fail_closed_observed
        return {"case":"failure-recovery","status":"passed" if ok else "failed","recovered":recovered,
                "worker_restarts_before":initial.get("worker_restarts",0),"worker_restarts_after":final.get("worker_restarts",0),
                "failure_output_rms_db_samples":silence_samples[-8:],"fail_closed_observed":fail_closed_observed,
                "observations":observations,"error":None if ok else "worker did not recover or fail-closed silence was not observed"}
    except Exception as exc:
        return {"case":"failure-recovery","status":"failed","error":type(exc).__name__+": "+str(exc),"observations":observations}
    finally:
        host.close()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--tree", required=True, type=Path, help="extracted tree root containing FLUXFORM/")
    parser.add_argument("--model", type=Path, default=None,
                        help="authorized RVC .pth model (default: packaged voices/deffy/deffy.pth)")
    parser.add_argument("--index", type=Path, default=None,
                        help="matching .index for valid-index case (default: bundled deffy index when using the bundled model)")
    parser.add_argument("--json", required=True, type=Path)
    parser.add_argument("--case-seconds", type=float, default=20.0)
    parser.add_argument("--cases", default="no-index,missing-index,valid-index")
    args = parser.parse_args()
    root = args.tree.resolve()
    probe = payload_probe(root)
    model = args.model
    index = args.index
    bundled_index = probe["paths"].get("default_voice_index")
    if model is None and probe["paths"].get("default_voice_model"):
        model = Path(probe["paths"]["default_voice_model"])
    if (index is None and args.model is None and bundled_index is not None and
            Path(bundled_index).is_file()):
        index = Path(bundled_index)
    result = {"schema_version": 1, "generated_utc": utcnow(), "target_tree": str(root),
              "model": None if model is None or not model.is_file() else
                       {"path": str(model), "sha256": sha256(model), "bytes": model.stat().st_size},
              "index": None if index is None or not index.is_file() else
                       {"path": str(index), "sha256": sha256(index), "bytes": index.stat().st_size},
              "payload_probe": probe, "cases": []}
    if probe.get("error"):
        result.update(status="failed", error=probe["error"])
    elif model is None or not model.is_file():
        result.update(status="failed", error="voice model missing: " + str(model))
    else:
        cases = [x.strip() for x in args.cases.split(",") if x.strip()]
        for case in cases:
            if case == "valid-index" and (index is None or not index.is_file()):
                result["cases"].append({"case": case, "status": "failed", "error": "valid index input missing"})
                continue
            result["cases"].append(run_case(root, probe["paths"], model.resolve(), index,
                                            case, args.case_seconds))
        total_delta = sum(case.get("converted_block_delta", 0) for case in result["cases"])
        result["cases"].append(run_failure_recovery(root, probe["paths"], model.resolve()))
        result["total_converted_block_delta"] = total_delta
        result["total_case_seconds_requested"] = sum(case.get("seconds_requested", 0) for case in result["cases"] if case.get("status") == "passed")
        failures = [case["case"] for case in result["cases"] if case.get("status") != "passed"]
        result["failures"] = failures
        result["status"] = "failed" if failures else "passed"
    args.json.parent.mkdir(parents=True, exist_ok=True)
    args.json.write_text(json.dumps(result, indent=1) + "\n", encoding="utf-8")
    print(json.dumps({"status": result["status"], "cases": result.get("cases"), "error": result.get("error")}, indent=1))
    return 2 if result["status"] != "passed" else 0


if __name__ == "__main__":
    sys.exit(main())
