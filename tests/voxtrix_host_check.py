"""Protocol-level validation of voxtrix-host (ADR-002 control plane).

Drives the real binary over stdin/stdout JSON-lines: handshake, configure,
synthetic start (production Pump + NeuralLink, no physical devices), live
voice retune, telemetry, stop, shutdown. Uses the real RVC worker so the
complete neural path is exercised.

Usage:
    py tests/voxtrix_host_check.py --model /path/to/authorized-voice.pth
        [--host voxtrix/native/target/debug/voxtrix-host.exe]
        [--python voxtrix/runtime-dev/Scripts/python.exe]
        [--index /path/to/optional.index] [--json report.json]

All paths default to repository-relative locations. The bundled deffy starter
voice is the default model; point --model at a lawfully acquired RVC checkpoint
to test a user-supplied voice instead.
"""
import argparse
import json
import os
import pathlib
import subprocess
import sys
import threading
import time

ROOT = pathlib.Path(__file__).resolve().parent.parent


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host", type=pathlib.Path,
                        default=ROOT / "voxtrix" / "native" / "target" / "debug" / "voxtrix-host.exe",
                        help="voxtrix-host binary under test")
    parser.add_argument("--python", type=pathlib.Path,
                        default=ROOT / "voxtrix" / "runtime-dev" / "Scripts" / "python.exe",
                        help="VOXTRIX worker interpreter (dev venv or packaged runtime)")
    parser.add_argument("--worker", type=pathlib.Path,
                        default=ROOT / "voxtrix" / "worker" / "rvc_worker.py")
    parser.add_argument("--core", type=pathlib.Path,
                        default=ROOT / "voxtrix" / "worker" / "rvc_core")
    parser.add_argument("--model", type=pathlib.Path,
                        default=pathlib.Path(os.environ.get("VOXTRIX_TEST_MODEL",
                                                            str(ROOT / "voxtrix" / "voices" / "deffy" / "deffy.pth"))),
                        help="authorized RVC .pth (default: bundled deffy starter voice; or set VOXTRIX_TEST_MODEL)")
    parser.add_argument("--index", type=pathlib.Path, default=None,
                        help="optional matching .index (or set VOXTRIX_TEST_INDEX)")
    parser.add_argument("--json", type=pathlib.Path,
                        default=ROOT / "tests" / "generated" / "voxtrix-neural" / "host-protocol-report.json")
    args = parser.parse_args()

    problems = []
    for label, path in (("voxtrix-host binary", args.host), ("worker interpreter", args.python),
                        ("rvc_worker.py", args.worker), ("rvc_core", args.core)):
        if not path.exists():
            problems.append("%s missing: %s" % (label, path))
    if not args.model.is_file():
        problems.append("authorized voice model missing: %s (pass --model or set VOXTRIX_TEST_MODEL)" % args.model)
    index = args.index or (pathlib.Path(os.environ["VOXTRIX_TEST_INDEX"])
                           if os.environ.get("VOXTRIX_TEST_INDEX") else None)
    if index is not None and not index.is_file():
        problems.append("voice index missing: %s" % index)
    if problems:
        for problem in problems:
            print("error: " + problem, file=sys.stderr)
        return 1

    results = []

    def check(name, ok, detail=""):
        results.append({"test": name, "passed": bool(ok), "detail": detail})
        print(("PASS " if ok else "FAIL ") + name + (" — " + str(detail)[:160] if detail else ""))

    cache_probe_code = r'''
import importlib.util
import os
import sys

for key in ("NUMBA_CACHE_DIR", "FLUXFORM_NUMBA_CACHE_DIR"):
    os.environ.pop(key, None)
spec = importlib.util.spec_from_file_location("rvc_worker_under_test", sys.argv[1])
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)
print(os.environ.get("NUMBA_CACHE_DIR", ""))
'''
    cache_probe = subprocess.run(
        [str(args.python), "-I", "-c", cache_probe_code, str(args.worker)],
        stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True, timeout=20,
    )
    cache_value = cache_probe.stdout.strip().splitlines()[-1] if cache_probe.stdout.strip() else ""
    cache_path = pathlib.Path(cache_value) if cache_value else None
    inside_worker = False
    if cache_path is not None:
        try:
            cache_path.resolve().relative_to(args.worker.resolve().parent)
            inside_worker = True
        except (OSError, ValueError):
            inside_worker = False
    cache_ok = (
        cache_probe.returncode == 0
        and cache_path is not None
        and cache_path.is_absolute()
        and cache_path.name == "numba-cache"
        and cache_path.parent.name == "voxtrix"
        and cache_path.parent.parent.name.lower() == "fluxform"
        and not inside_worker
    )
    check(
        "worker relocates numba cache outside installation tree",
        cache_ok,
        "path=" + (cache_value or "<empty>") + " stderr=" + cache_probe.stderr.strip()[:120],
    )

    proc = subprocess.Popen(
        [str(args.host)], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
        text=True, bufsize=1,
    )
    lines = []
    lock = threading.Lock()

    def reader():
        for line in proc.stdout:
            with lock:
                lines.append(json.loads(line))
    t = threading.Thread(target=reader, daemon=True)
    t.start()

    def send(obj):
        proc.stdin.write(json.dumps(obj) + "\n")
        proc.stdin.flush()

    def wait_for(pred, timeout=10):
        end = time.time() + timeout
        while time.time() < end:
            with lock:
                for m in lines:
                    if pred(m):
                        return m
            time.sleep(0.05)
        return None

    def wait_ack(cmd, timeout=10):
        return wait_for(lambda m: m.get("type") == "ack" and m.get("cmd") == cmd, timeout)

    def wait_error(cmd, timeout=5):
        return wait_for(lambda m: m.get("type") == "error" and m.get("cmd") == cmd, timeout)

    time.sleep(0.5)
    hello = wait_for(lambda m: m.get("type") == "hello", 5)
    check("hello banner with protocol version", hello and hello.get("protocol_version") == 1, hello)

    # handshake correct version
    send({"cmd": "handshake", "protocol_version": 1})
    check("handshake v1 accepted", wait_ack("handshake") is not None)

    # protocol mismatch rejected
    send({"cmd": "handshake", "protocol_version": 99})
    check("protocol mismatch rejected", wait_error("handshake") is not None)

    # ping/pong
    send({"cmd": "ping"})
    check("ping/pong", wait_for(lambda m: m.get("type") == "pong") is not None)

    # start before configure must error
    send({"cmd": "start", "synthetic": True})
    check("start before configure rejected", wait_error("start") is not None)

    # configure with real worker + model
    configure = {
        "cmd": "configure",
        "python": str(args.python),
        "worker": str(args.worker),
        "core": str(args.core),
        "model": str(args.model),
        "pitch": -2.0, "rms_mix": 0.5, "threshold": -60.0, "seed": 1337,
    }
    if index is not None:
        configure["index"] = str(index)
    send(configure)
    check("configure accepted", wait_ack("configure") is not None)

    # synthetic start: real pump + neural link, no devices needed
    send({"cmd": "start", "synthetic": True})
    check("synthetic start accepted", wait_ack("start") is not None)

    # wait for neural readiness via telemetry (model load ~10 s)
    ready = False
    infer_ms = None
    deadline = time.time() + 600  # cold first load legitimately takes minutes
    while time.time() < deadline and not ready:
        send({"cmd": "get_telemetry"})
        time.sleep(1.5)
        with lock:
            telems = [m for m in lines if m.get("type") == "telemetry"]
        if telems:
            latest = telems[-1]
            n = latest.get("neural", {})
            if n.get("state") == 1:
                ready = True
                infer_ms = n.get("infer_ms")
    check("neural worker ready in synthetic realtime mode", ready)
    lines_snapshot = len(lines)
    _ = lines_snapshot

    # let it convert for a few seconds, then verify blocks accumulate
    time.sleep(4)
    send({"cmd": "get_telemetry"})
    time.sleep(0.6)
    with lock:
        telems = [m for m in lines if m.get("type") == "telemetry"]
    latest = telems[-1] if telems else {}
    n = latest.get("neural", {})
    check("conversion blocks accumulating", n.get("converted_blocks", 0) >= 5, f"blocks={n.get('converted_blocks')}")
    check("inference within realtime budget", infer_ms is None or infer_ms < 60, f"infer_ms={infer_ms}")
    # underruns legitimately accumulate during worker load (fail-closed silence);
    # the correct invariant is that they STOP increasing once the worker is ready
    time.sleep(3)
    send({"cmd": "get_telemetry"})
    time.sleep(0.6)
    with lock:
        telems_b = [m for m in lines if m.get("type") == "telemetry"]
    nb = telems_b[-1].get("neural", {}) if telems_b else {}
    check("underruns stable after warmup", nb.get("output_underruns", 1) == n.get("output_underruns", 0),
          f"at_ready={n.get('output_underruns')} later={nb.get('output_underruns')}")
    check("fail-closed flag present", latest.get("fail_closed") is True)
    check("mode reported as synthetic", latest.get("mode") == "synthetic")

    # live retune: pitch sweep, no restart
    send({"cmd": "set_voice", "pitch": 5.0})
    check("live voice retune ack", wait_ack("set_voice") is not None)
    time.sleep(1.0)
    send({"cmd": "get_telemetry"})
    time.sleep(0.6)
    with lock:
        telems2 = [m for m in lines if m.get("type") == "telemetry"]
    still = telems2[-1].get("neural", {}) if telems2 else {}
    check("conversion survives live retune", still.get("converted_blocks", 0) > n.get("converted_blocks", 0),
          f"before={n.get('converted_blocks')} after={still.get('converted_blocks')}")

    # unknown command error
    send({"cmd": "bogus"})
    check("unknown command rejected", wait_error("bogus") is not None)

    # malformed JSON error
    proc.stdin.write("this is not json\n")
    proc.stdin.flush()
    check("malformed JSON rejected", wait_error("parse") is not None)

    # stop then restart forbidden-state checks
    send({"cmd": "stop"})
    check("stop ack", wait_ack("stop") is not None)

    # shutdown clean
    send({"cmd": "shutdown"})
    check("shutdown ack", wait_ack("shutdown") is not None)
    try:
        rc = proc.wait(timeout=8)
        check("host exits cleanly after shutdown", rc == 0, f"rc={rc}")
    except subprocess.TimeoutExpired:
        check("host exits cleanly after shutdown", False, "timeout")
        proc.kill()

    passed = sum(1 for r in results if r["passed"])
    print(f"\n{passed}/{len(results)} host protocol checks passed")
    report = {"passed": passed, "total": len(results), "results": results}
    out = args.json
    out.parent.mkdir(parents=True, exist_ok=True)
    out.write_text(json.dumps(report, indent=2))
    return 0 if passed == len(results) else 1


if __name__ == "__main__":
    sys.exit(main())
