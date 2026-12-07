"""Run the complete b3/candidate validation transcript sequentially."""
import argparse
import subprocess
import sys
import time
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
G = HERE / "generated"
PY = (ROOT / "dist" / "PORTABLE" / "FLUXFORM" / "runtime" / "python.exe").resolve()
SRC = (ROOT / "dist" / "PORTABLE" / "FLUXFORM" / "vendor" / "dot" / "src" / "dot").resolve()
RC3 = (ROOT / "dist" / "PORTABLE" / "FLUXFORM" / "vendor" / "fluxrefine" / "rc3").resolve()
A0 = (G / "art0.png").resolve()
A1 = (G / "art1.png").resolve()
REPLAY = (HERE / "replay_worker.py").resolve()


def run(log, name, cmd):
    log.write("\n=== %s %s ===\n" % (name, time.strftime("%H:%M:%S")))
    log.flush()
    proc = subprocess.run([str(x) for x in cmd], stdout=log, stderr=subprocess.STDOUT)
    log.write("%s rc=%d\n" % (name, proc.returncode))
    log.flush()
    print("%s rc=%d" % (name, proc.returncode), flush=True)
    return proc.returncode


def gui_args(result):
    return [PY, SRC, RC3, REPLAY, A0, A1, result]


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--exe", type=Path, default=G / "b3-dist" / "FLUXFORM.exe")
    parser.add_argument("--prefix", default="b3")
    args = parser.parse_args()
    exe = args.exe.resolve()
    prefix = args.prefix
    log_path = G / (prefix + "-final-validation.log")
    G.mkdir(exist_ok=True)
    failures = []

    def artifact(kind):
        return G / (prefix + "-" + kind)

    with log_path.open("w", encoding="utf-8") as log:
        steps = [
            ("registry", [PY, HERE / "verify_registry.py", SRC], artifact("verify-registry.txt")),
            ("shm", [PY, HERE / "verify_shm_protocol.py", "--json", artifact("verify-shm-protocol.json")], None),
            ("roi", [PY, HERE / "verify_roi_compositor.py", "--source", SRC, "--json", artifact("verify-roi-compositor.json")], None),
            ("test", [exe, "--test", PY, SRC, artifact("test.json")], None),
            ("alpha1", [exe, "--alpha1-test", PY, SRC, artifact("alpha1-test.json")], None),
            ("alpha2", [exe, "--alpha2-test"] + gui_args(artifact("alpha2-test.json")), None),
            ("alpha3", [exe, "--alpha3-test"] + gui_args(artifact("alpha3-test.json")), None),
            ("beta", [exe, "--beta-test"] + gui_args(artifact("beta-test.json")), None),
            ("heartlink_gui", [exe, "--heartlink-test"] + gui_args(artifact("heartlink-test.json")), None),
            ("verify_heartlink", [PY, HERE / "verify_heartlink.py", "--source", SRC, "--rc3", RC3, "--avatar", A0, "--target", A1], None),
        ]
        for name, cmd, redirect in steps:
            if redirect:
                with redirect.open("w", encoding="utf-8") as out:
                    proc = subprocess.run([str(x) for x in cmd], stdout=out, stderr=subprocess.STDOUT)
                log.write("\n=== %s %s ===\n%s rc=%d\n" % (name, time.strftime("%H:%M:%S"), name, proc.returncode))
                print("%s rc=%d" % (name, proc.returncode), flush=True)
                rc = proc.returncode
            else:
                rc = run(log, name, cmd)
            if rc:
                failures.append(name)
    print("validation failures:", failures, flush=True)
    return 2 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
