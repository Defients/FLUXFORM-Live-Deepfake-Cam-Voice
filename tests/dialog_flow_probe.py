# End-to-end verification of the themed unsaved-appearance dialog:
# dirty a slider, close, cancel (app stays), close again, exit-without-saving
# (app must terminate).  Portable settings are protected as in the chrome probe.
import ctypes
import os
import shutil
import subprocess
import sys
import time
from ctypes import wintypes

user32 = ctypes.windll.user32
EnumWindowsProc = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)


def find_portal():
    found = []

    def callback(hwnd, lparam):
        if user32.IsWindowVisible(hwnd):
            length = user32.GetWindowTextLengthW(hwnd)
            if length:
                buf = ctypes.create_unicode_buffer(length + 1)
                user32.GetWindowTextW(hwnd, buf, length + 1)
                if "FLUXFORM" in buf.value and "PORTAL" in buf.value:
                    found.append(hwnd)
        return True

    user32.EnumWindows(EnumWindowsProc(callback), 0)
    return found[0] if found else None


def click(x, y):
    user32.SetCursorPos(x, y)
    time.sleep(0.08)
    user32.mouse_event(0x0002, 0, 0, 0, 0)
    user32.mouse_event(0x0004, 0, 0, 0, 0)
    time.sleep(0.35)


def drag(x1, y1, x2, y2):
    user32.SetCursorPos(x1, y1)
    time.sleep(0.1)
    user32.mouse_event(0x0002, 0, 0, 0, 0)
    for i in range(1, 15):
        user32.SetCursorPos(x1 + (x2 - x1) * i // 14, y1 + (y2 - y1) * i // 14)
        time.sleep(0.02)
    user32.mouse_event(0x0004, 0, 0, 0, 0)
    time.sleep(0.3)


def main():
    here = os.path.dirname(os.path.abspath(__file__))
    root = os.path.abspath(os.path.join(here, "..", "dist", "HEARTLINK", "FLUXFORM"))
    exe = os.path.join(root, "FLUXFORM.exe")
    prefs = os.path.join(root, "settings", "heartlink.xml")
    moved = []
    for candidate in (prefs, prefs + ".bak"):
        if os.path.exists(candidate):
            shutil.move(candidate, candidate + ".probe-backup")
            moved.append(candidate)
    proc = subprocess.Popen([exe])
    try:
        hwnd = None
        for _ in range(60):
            time.sleep(0.5)
            hwnd = find_portal()
            if hwnd:
                break
        if not hwnd:
            print("FAIL: portal window not found")
            return 2
        user32.SetWindowPos(hwnd, 0, 560, 290, 1440, 860, 0x0040)
        time.sleep(0.5)
        user32.keybd_event(0x12, 0, 0, 0)
        user32.keybd_event(0x12, 0, 2, 0)
        user32.SetForegroundWindow(hwnd)
        time.sleep(2.0)
        rect = wintypes.RECT()
        user32.GetWindowRect(hwnd, ctypes.byref(rect))
        left, top, right = rect.left, rect.top, rect.right

        # navigate to refinement and dirty the midline slider
        click(left + 90, top + 212)
        time.sleep(1.0)
        drag(right - 210, top + 475, right - 130, top + 475)
        time.sleep(0.5)

        # close -> dialog; press Cancel; app must survive
        click(right - 34, top + 30)
        time.sleep(1.2)
        if proc.poll() is not None:
            print("FAIL: app exited before dialog interaction")
            return 1
        click(1436, 781)  # Cancel
        time.sleep(1.0)
        if proc.poll() is not None:
            print("FAIL: Cancel terminated the application")
            return 1
        print("cancel path ok: application still running")
        if not find_portal():
            print("FAIL: portal window gone after Cancel")
            return 1

        # close again -> dialog; Exit without saving; app must terminate
        click(right - 34, top + 30)
        time.sleep(1.2)
        click(1322, 781)  # Exit without saving
        for _ in range(20):
            time.sleep(0.4)
            if proc.poll() is not None:
                print("exit-without-saving path ok: application terminated, code", proc.returncode)
                return 0
        print("FAIL: application still running after Exit without saving")
        return 1
    finally:
        try:
            proc.kill()
        except Exception:
            pass
        for candidate in moved:
            if os.path.exists(candidate + ".probe-backup"):
                if os.path.exists(candidate):
                    os.remove(candidate)
                shutil.move(candidate + ".probe-backup", candidate)
        for candidate in (prefs, prefs + ".bak"):
            if os.path.exists(candidate) and candidate not in moved:
                os.remove(candidate)


if __name__ == "__main__":
    sys.exit(main())
