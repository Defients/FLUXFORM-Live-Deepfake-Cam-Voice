"""Launch the installed DOT loop with explicit camera and scheduling choices."""
import argparse
import ctypes as C
import os
from pathlib import Path
import sys


SOURCE_TREE = Path(__file__).resolve().parents[1]
DEFAULTS = {
    "DOT_FLUX_PROFILE": "equilibrium",
    "DOT_FLUXCORE_MODE": "fp32_graph",
    "DOT_FLUXCORE_CONCURRENCY": "ahead",
    "DOT_FLUXCORE_RESIDENCY": "resident",
    "DOT_FLUXCORE_HUD": "cached",
    "DOT_FLUXCORE_COMPOSITE": "full",
    "DOT_FLUXCORE_UI": "wait",
    "DOT_FLUXSCOPE": "sampled",
}


def schedule(priority, affinity):
    if os.name != "nt":
        raise OSError("The CAMTRIX Windows launcher requires Windows")
    kernel = C.WinDLL("kernel32", use_last_error=True)
    kernel.GetCurrentProcess.restype = C.c_void_p
    process = C.c_void_p(kernel.GetCurrentProcess())
    values = {"high": 0x80, "above_normal": 0x8000, "normal": 0x20, "inherit": None}
    if values[priority] is not None and not kernel.SetPriorityClass(process, values[priority]):
        raise C.WinError(C.get_last_error())
    if affinity.casefold() != "inherit":
        try:
            mask = int(affinity, 16)
        except ValueError as exc:
            raise ValueError("Affinity must be a hex CPU mask or inherit") from exc
        if not 0 < mask < (1 << (8 * C.sizeof(C.c_size_t))):
            raise ValueError("Affinity must fit a nonzero CPU mask")
        if not kernel.SetProcessAffinityMask(process, C.c_size_t(mask)):
            raise C.WinError(C.get_last_error())


def baseline_index(backend, name):
    # Keep the original VideoCaptureAsync path and restrict its CAP_ANY registry
    # to the known backend so the same integer cannot open a different camera.
    code = {"msmf": 1400, "dshow": 700}[backend]
    names = ("MSMF", "DSHOW", "GSTREAMER", "UEYE", "WINRT", "OBSENSOR", "V4L2",
             "AVFOUNDATION", "ANDROID", "FIREWIRE", "OPENNI", "OPENNI2", "ARAVIS", "INTEL_MFX")
    os.environ["OPENCV_VIDEOIO_PRIORITY_LIST"] = backend.upper()
    for other in names:
        os.environ["OPENCV_VIDEOIO_PRIORITY_" + other] = "1000" if other == backend.upper() else "0"
    sys.path.append(str(SOURCE_TREE / "src" / "dot"))
    import cv2
    from camtrix.devices import inventory
    if tuple(cv2.videoio_registry.getCameraBackends()) != (code,):
        raise RuntimeError("Could not isolate OpenCV's camera backends for the legacy baseline")
    all_devices, errors = inventory()
    devices = [d for d in all_devices if d.backend == backend and (d.name or "").casefold() == name.casefold()]
    if len(devices) != 1 or devices[0].classification != "virtual":
        raise RuntimeError("Legacy comparison requires an unambiguous named virtual camera%s" %
                           ((": " + errors[backend]) if backend in errors else ""))
    return devices[0].index


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    selected = parser.add_mutually_exclusive_group(required=True)
    selected.add_argument("--profile", help="Separate CAMTRIX settings file")
    selected.add_argument("--baseline-device", help="Benchmark-only legacy virtual camera name")
    parser.add_argument("--baseline-backend", choices=("msmf", "dshow"), default="msmf")
    parser.add_argument("--source", default="data/1.png")
    parser.add_argument("--preset", default="natural_live")
    parser.add_argument("--config", default="configs/simswap.yaml")
    parser.add_argument("--root", default=str(SOURCE_TREE))
    parser.add_argument("--priority", choices=("high", "above_normal", "normal", "inherit"),
                        default=os.environ.get("DOT_CAMTRIX_PRIORITY", "high"))
    parser.add_argument("--affinity", default=os.environ.get("DOT_CAMTRIX_AFFINITY", "FFFF"))
    parser.add_argument("--base-lock", action="store_true", help="Use existing FLUXCORE base-trial safeguards")
    args = parser.parse_args(argv)
    if args.baseline_device and not os.environ.get("DOT_CAMTRIX_LIVE_TRIAL"):
        parser.error("--baseline-device is only available for timed comparisons")
    root = Path(args.root).resolve()
    sys.path.insert(0, str(SOURCE_TREE / "src"))
    for name, value in DEFAULTS.items():
        os.environ.setdefault(name, value)
    if args.base_lock:
        os.environ["DOT_FLUXCORE_BENCH_LOCK"] = "1"
    else:
        os.environ.pop("DOT_FLUXCORE_BENCH_LOCK", None)
    os.chdir(root)
    schedule(args.priority, args.affinity)
    if args.profile:
        target = ["--camtrix-profile", args.profile]
    else:
        target = ["--target", str(baseline_index(args.baseline_backend, args.baseline_device))]
    print("[CAMTRIX] CPU priority %s, affinity %s" % (args.priority, args.affinity), flush=True)
    from dot.__main__ import main as dot_main
    from dot import __file__ as module_path
    print("[CAMTRIX] DOT source: " + str(module_path), flush=True)
    dot_main(args=["-c", args.config, "--source", args.source, "--use_gpu",
                   "--gpen_type", "gpen_256", "--preset", args.preset,
                   "--gpen_strength", "0.25", *target], prog_name="DOT CAMTRIX")


if __name__ == "__main__":
    try:
        main()
    except (ValueError, OSError) as exc:
        print("CAMTRIX: %s" % exc, file=sys.stderr)
        raise SystemExit(2)
