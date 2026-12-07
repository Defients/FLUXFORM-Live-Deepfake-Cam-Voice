"""Check the private adapter against a live camera with neutral output.

Print aggregate results only. No images, names, identifiers, or log files are retained.
Run with the existing DOT Python from the PORTAL project root.
"""
import argparse
import json
import os
from pathlib import Path
import struct
import subprocess
import sys
import threading


def packets(stream):
    while True:
        header = stream.read(9)
        if not header:
            return
        kind, revision, size = struct.unpack("<BII", header)
        data = stream.read(size)
        if len(data) != size:
            raise RuntimeError("Incomplete IPC packet")
        yield kind, revision, None if kind == 1 else json.loads(data)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("source", type=Path)
    args = parser.parse_args()
    worker = [sys.executable, "-I", "-B", "-u",
              str(Path(__file__).resolve().parents[1] / "engine" / "portal_worker.py")]
    env = os.environ.copy()
    env["PATH"] = str(Path(sys.executable).parent / "Library" / "bin") + os.pathsep + env["PATH"]

    def command(mode, *options):
        return worker + [mode, "--source", str(args.source)] + list(options)

    def query(mode, *options):
        from io import BytesIO
        check = subprocess.run(command(mode, *options), stdout=subprocess.PIPE,
                               stderr=subprocess.DEVNULL, timeout=10, env=env)
        _, _, data = next(packets(BytesIO(check.stdout)))
        return data

    from contextlib import suppress
    result = query("discover")
    choices = [d for d in result.get("devices", []) if d["classification"] == "physical"]
    outcome = {"physical_endpoints": len(choices), "advertised_modes": 0,
               "capture_verified": False, "neutral_frame_packets": 0}
    for camera in choices:
        selection = ("--device", camera["device"], "--backend", camera["backend"])
        with suppress(TimeoutError, subprocess.TimeoutExpired):
            modes = query("caps", *selection).get("formats", [])
            if not modes:
                continue
            outcome["advertised_modes"] = len(modes)
            chosen = next((m for m in modes if m["width"] == 1280 and m["height"] == 720 and
                           m["fps"] is not None and abs(m["fps"] - 30) < .1), None)
            if chosen is None:
                continue
            with subprocess.Popen(command("camera", *selection), stdin=subprocess.PIPE,
                                  stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, env=env) as child:
                guard = threading.Timer(18, child.kill)
                guard.start()
                try:
                    child.stdin.write(b'{"revision":1,"geometry":{}}\n')
                    child.stdin.flush()
                    snapshots = []
                    for kind, _, content in packets(child.stdout):
                        if kind == 1:
                            outcome["neutral_frame_packets"] += 1
                        elif kind == 4 and content["capture"] is not None:
                            snapshots.append(content)
                            if len(snapshots) == 4:
                                break
                        elif kind == 3:
                            outcome["failure_kind"] = "camera_or_detector_start"
                            break
                    if snapshots:
                        outcome["capture_fps"] = round(snapshots[-1]["capture"], 2)
                        outcome["capture_verified"] = len(snapshots) == 4 and outcome["capture_fps"] > 0
                    with suppress(OSError):
                        child.stdin.write(b'{"stop":true}\n')
                        child.stdin.close()
                    child.wait(timeout=3)
                finally:
                    guard.cancel()
                    if child.poll() is None:
                        child.kill()
                if outcome["capture_verified"]:
                    outcome["backend"] = camera["backend"]
                    break
    print(json.dumps(outcome))
    return 0 if outcome["capture_verified"] and not outcome["neutral_frame_packets"] else 2


if __name__ == "__main__":
    sys.exit(main())
