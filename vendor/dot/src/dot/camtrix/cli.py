"""Camera inventory, live diagnostics, and profile configuration."""

import argparse
from dataclasses import asdict
import json
import os
from pathlib import Path
import subprocess
import sys
from time import perf_counter

from .capture import Camera
from .config import CONTROLS, PIXELS, Settings, load, save
from .controls import camera_controls
from .devices import inventory, resolve
from .directshow import DirectReader
from .windows import MediaReader


def write_report(output, report):
    if output:
        path = Path(output)
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(json.dumps(report, indent=2, allow_nan=False) + "\n", encoding="utf-8")


def capabilities(backend, device_id):
    devices, _ = inventory()
    matches = [d for d in devices if d.backend == backend and d.identity == device_id]
    if len(matches) != 1:
        return dict(availability="missing_or_ambiguous", formats=[])
    try:
        reader = (MediaReader if backend == "msmf" else DirectReader)(matches[0])
    except (OSError, RuntimeError) as exc:
        return dict(availability="open_failed", formats=[], error=str(exc))
    try:
        modes = list(dict.fromkeys(mode for mode, _ in reader.modes()))
        source = reader.source if backend == "msmf" else reader.filter
        return dict(availability="opened", formats=[asdict(mode) for mode in modes],
                    controls=camera_controls(source, {}))
    except (OSError, RuntimeError) as exc:
        return dict(availability="opened", formats=[], error=str(exc))
    finally:
        reader.close()


def guarded_caps(backend, device_id, seconds=5):
    env = os.environ.copy()
    package_parent = str(Path(__file__).resolve().parents[1])
    existing = env.get("PYTHONPATH")
    env["PYTHONPATH"] = os.pathsep.join([package_parent] + ([existing] if existing else []))
    try:
        run = subprocess.run([sys.executable, "-B", "-m", "camtrix.cli", "_caps", backend, device_id],
                             capture_output=True, encoding="utf-8", timeout=seconds, env=env)
        if run.returncode:
            return dict(availability="probe_failed", formats=[], error=(run.stderr or run.stdout).strip()[-900:])
        return json.loads(run.stdout)
    except (subprocess.TimeoutExpired, json.JSONDecodeError) as exc:
        return dict(availability="probe_failed", formats=[], error=str(exc))


def list_devices(args):
    devices, errors = inventory()
    rows = []
    for device in devices:
        if args.name and args.name.casefold() not in (device.name or "").casefold():
            continue
        item = device.report()
        if args.formats and device.identity:
            item.update(guarded_caps(device.backend, device.identity))
        rows.append(item)
        label = device.name or "(unnamed)"
        print("%-5s %2d  %-35s  %-8s  %s  %s" %
              (device.backend, device.index, label, device.classification,
               device.identity or "(no ID)", item["availability"]))
        if item.get("error"):
            print("    " + item["error"])
        formats = item.get("formats", [])
        if formats:
            print("    %d advertised formats; %d supported hardware controls" %
                  (len(formats), len(item.get("controls", {}))))
            for mode in formats[:8]:
                print("    %dx%d %s  %s FPS (%s to %s)" %
                      (mode["width"], mode["height"], mode["pixel_format"], mode["fps"],
                       mode["min_fps"], mode["max_fps"]))
    for backend, error in errors.items():
        print("%s enumeration: %s" % (backend, error), file=sys.stderr)
    write_report(args.out, {"devices": rows, "enumeration_errors": errors})
    return 0 if rows else 2


def settings_for(args):
    if getattr(args, "profile", None):
        if args.device_id or args.device or args.index is not None or args.backend != "auto" or args.opencv:
            raise ValueError("A profile supplies its own device selection")
        return load(args.profile)
    return Settings(device_id=args.device_id, device_name=args.device, camera_index=args.index,
                    backend=args.backend, engine="opencv" if args.opencv else "native",
                    resolution=args.size, fps=args.fps, pixel_format=args.format,
                    allow_physical=args.allow_physical, mirror=not args.no_mirror,
                    crop=args.crop, controls=dict(args.control) if args.control else {},
                    reconnect_attempts=args.reconnect)


def configure(args):
    settings = settings_for(args)
    devices, _ = inventory()
    endpoints = resolve(devices, settings)
    if any(d.classification != "virtual" for d in endpoints) and not settings.allow_physical:
        raise ValueError("Pass --allow-physical to authorize unfiltered camera input")
    values = asdict(settings)
    if settings.engine == "native":
        values.update(device_name=None, camera_index=None, device_id=endpoints[0].identity)
    if settings.controls:
        caps = [guarded_caps(d.backend, d.identity).get("controls", {}) for d in endpoints]
        if not any(set(settings.controls) <= set(reported) for reported in caps):
            raise ValueError("The selected backend did not report those hardware controls")
    path = Path(args.out)
    path.parent.mkdir(parents=True, exist_ok=True)
    save(path, Settings(**values))
    print("Saved %s for %s (%s)" % (path, endpoints[0].name, endpoints[0].identity))
    return 0


def observe(camera, seconds):
    end = perf_counter() + seconds
    cursor, skipped, frames = 0, 0, 0
    while perf_counter() < end:
        camera.raise_if_terminal()
        packet = camera.read_latest(cursor, timeout=min(.1, max(0, end - perf_counter())))
        if packet is not None:
            if cursor:
                skipped += max(0, packet.sequence - cursor - 1)
            cursor = packet.sequence
            frames += 1
    return dict(samples=frames, mailbox_skips=skipped)


def capture_test(settings, seconds, warmup, controlled_motion=False):
    camera = Camera(settings)
    status, error, consumer = "measured", None, None
    try:
        camera.start()
        camera.wait_ready(settings.startup_timeout * (settings.reconnect_attempts + 1) + 4)
        observe(camera, warmup)
        camera.reset_metrics()
        consumer = observe(camera, seconds)
    except (RuntimeError, ValueError, OSError) as exc:
        status, error = "failed", str(exc)
    finally:
        result = camera.snapshot()
        camera.stop()
    if status == "measured" and not result["counts"].get("frames"):
        status, error = "failed", "No frames arrived inside the measurement window"
    return dict(status=status, error=error, controlled_motion=controlled_motion,
                seconds=seconds, warmup=warmup, consumer=consumer, acquisition=result,
                shutdown=camera.state)


def summarize_trial(report):
    acquisition = report["acquisition"]
    fmt = acquisition["mode"]
    goal = acquisition["fps"]["requested"]
    print("Capture status: %s%s" % (report["status"], ": " + report["error"] if report["error"] else ""))
    if fmt:
        print("%s %dx%d %s  requested FPS: %s  negotiated FPS: %s" %
              (acquisition["device"]["backend"], fmt["width"], fmt["height"], fmt["pixel_format"],
               goal, fmt["fps"]))
    for key in ("capture", "sample_distinct_estimate", "sample_duplicate"):
        value = acquisition["fps"][key]
        print("    %s: %s" % (key, "%.2f FPS" % value if value is not None else "insufficient samples"))
    if not report["controlled_motion"]:
        print("    Repeat with controlled movement to assess distinct-frame throughput.")


def probe(args):
    settings = settings_for(args)
    report = capture_test(settings, args.seconds, args.warmup, args.controlled_motion)
    summarize_trial(report)
    write_report(args.out, report)
    return 0 if report["status"] == "measured" else 2


def dimension(text):
    values = tuple(int(n) for n in text.lower().split("x"))
    if len(values) != 2:
        raise argparse.ArgumentTypeError("Use WIDTHxHEIGHT")
    return values


def frame_rate(text):
    return "max" if text == "max" else float(text)


def property_value(text):
    key, _, value = text.partition("=")
    if key not in CONTROLS or not value:
        raise argparse.ArgumentTypeError("Use a supported control in name=value form")
    return key, float(value)


def add_selection(parser):
    group = parser.add_mutually_exclusive_group()
    group.add_argument("--device", help="Exact Windows device name")
    group.add_argument("--device-id")
    group.add_argument("--index", type=int, help="Index on an explicitly selected backend")
    parser.add_argument("--backend", choices=("auto", "msmf", "dshow"), default="auto")
    parser.add_argument("--opencv", action="store_true", help="Use explicit backend/index compatibility")
    parser.add_argument("--size", type=dimension, default=(1280, 720))
    parser.add_argument("--fps", type=frame_rate, default=60)
    parser.add_argument("--format", choices=PIXELS, default="auto")
    parser.add_argument("--allow-physical", action="store_true")
    parser.add_argument("--no-mirror", action="store_true")
    parser.add_argument("--crop", nargs=4, type=int, metavar=("X", "Y", "W", "H"))
    parser.add_argument("--control", action="append", type=property_value)
    parser.add_argument("--reconnect", type=int, default=0)


def main(argv=None):
    argv = sys.argv[1:] if argv is None else argv
    if len(argv) == 3 and argv[0] == "_caps":
        print(json.dumps(capabilities(argv[1], argv[2]), ensure_ascii=True))
        return 0
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="verb", required=True)
    listing = commands.add_parser("list", help="List Windows devices by endpoint identity")
    listing.add_argument("--formats", action="store_true", help="Open endpoints to read advertised capabilities")
    listing.add_argument("--name", help="Limit inventory to a name substring")
    listing.add_argument("--out", help="Write JSON diagnostics")
    listing.set_defaults(action=list_devices)
    configuration = commands.add_parser("configure", help="Create a separate camera profile")
    add_selection(configuration)
    configuration.set_defaults(reconnect=2, action=configure)
    configuration.add_argument("--out", required=True)
    diagnostic = commands.add_parser("probe", help="Measure live Windows capture of the selected device")
    add_selection(diagnostic)
    diagnostic.add_argument("--profile", help="Use an existing camera profile")
    diagnostic.add_argument("--seconds", type=float, default=10)
    diagnostic.add_argument("--warmup", type=float, default=2)
    diagnostic.add_argument("--controlled-motion", action="store_true")
    diagnostic.add_argument("--out", help="Write JSON diagnostics")
    diagnostic.set_defaults(action=probe)
    args = parser.parse_args(argv)
    try:
        if args.verb == "probe" and not (3 <= args.seconds <= 600 and 0 <= args.warmup <= 120):
            raise ValueError("Use 3 to 600 measured seconds and 0 to 120 warm-up seconds")
        return args.action(args)
    except (ValueError, TypeError, OSError) as exc:
        print("CAMTRIX: %s" % exc, file=sys.stderr)
        return 2


if __name__ == "__main__":
    raise SystemExit(main())
