# Interactive UI verification harness for the CORRUPTURE chrome revision.
# Drives the real FLUXFORM.exe with synthesized input and captures screenshots
# at each step so the window chrome, expander strip, scroll, double-click
# reset and themed unsaved dialog can be verified visually.
#
# The user's portable preferences are set aside for the duration of the probe
# so layout geometry is deterministic (1440x860, inspector 392) and restored
# afterwards regardless of outcome.
import ctypes
import os
import shutil
import subprocess
import sys
import time
from ctypes import wintypes

from PIL import ImageGrab

user32 = ctypes.windll.user32
OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "chrome-probe")
os.makedirs(OUT, exist_ok=True)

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


def window_rect(hwnd):
    rect = wintypes.RECT()
    user32.GetWindowRect(hwnd, ctypes.byref(rect))
    return rect.left, rect.top, rect.right, rect.bottom


def shot(name):
    path = os.path.join(OUT, name + ".png")
    try:
        ImageGrab.grab(all_screens=True).save(path)
    except TypeError:
        ImageGrab.grab().save(path)
    print("captured", name)


def click(x, y, double=False):
    user32.SetCursorPos(x, y)
    time.sleep(0.08)
    user32.mouse_event(0x0002, 0, 0, 0, 0)
    user32.mouse_event(0x0004, 0, 0, 0, 0)
    if double:
        time.sleep(0.07)
        user32.mouse_event(0x0002, 0, 0, 0, 0)
        user32.mouse_event(0x0004, 0, 0, 0, 0)
    time.sleep(0.3)


def wheel(x, y, delta):
    user32.SetCursorPos(x, y)
    time.sleep(0.1)
    user32.mouse_event(0x0800, 0, 0, delta, 0)
    time.sleep(0.3)


def drag(x1, y1, x2, y2):
    user32.SetCursorPos(x1, y1)
    time.sleep(0.1)
    user32.mouse_event(0x0002, 0, 0, 0, 0)
    steps = 14
    for i in range(1, steps + 1):
        user32.SetCursorPos(x1 + (x2 - x1) * i // steps, y1 + (y2 - y1) * i // steps)
        time.sleep(0.02)
    user32.mouse_event(0x0004, 0, 0, 0, 0)
    time.sleep(0.35)


def main():
    here = os.path.dirname(os.path.abspath(__file__))
    root = os.path.abspath(os.path.join(here, "..", "dist", "HEARTLINK", "FLUXFORM"))
    exe = os.path.join(root, "FLUXFORM.exe")
    prefs = os.path.join(root, "settings", "heartlink.xml")
    backup = prefs + ".probe-backup"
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
            print("portal window not found")
            return 2
        # Relocate onto the primary monitor centered, then force-foreground
        # with the alt-key allowance trick so synthesized input lands truly.
        user32.SetWindowPos(hwnd, 0, 560, 290, 1440, 860, 0x0040)
        time.sleep(0.5)
        user32.keybd_event(0x12, 0, 0, 0)
        user32.keybd_event(0x12, 0, 2, 0)
        user32.SetForegroundWindow(hwnd)
        time.sleep(2.5)
        left, top, right, bottom = window_rect(hwnd)
        print("window", left, top, right, bottom)
        shot("01-initial")

        # 2. window chrome: drag the caption band — the window should follow
        drag(left + 500, top + 30, left + 500 + 130, top + 30 + 90)
        time.sleep(0.6)
        l2, t2, r2, b2 = window_rect(hwnd)
        print("after caption drag:", l2, t2, r2, b2, "moved:", (l2, t2) != (left, top))
        shot("02-caption-drag")

        # 3. resize from the bottom-right corner
        drag(r2 - 3, b2 - 3, r2 - 3 + 120, b2 - 3 + 90)
        time.sleep(0.6)
        l3, t3, r3, b3 = window_rect(hwnd)
        print("after corner resize:", r3 - l3, b3 - t3, "resized:", (r3 - l3) != (r2 - l2))
        shot("03-corner-resize")

        # 4. double-click the caption band to maximize, then restore
        click(l3 + 500, t3 + 30, double=True)
        time.sleep(0.8)
        l4, t4, r4, b4 = window_rect(hwnd)
        print("after maximize dblclick:", l4, t4, r4, b4)
        shot("04-maximized")
        click(l4 + 500, t4 + 30, double=True)
        time.sleep(0.8)

        # back to deterministic geometry for the control probes
        user32.SetWindowPos(hwnd, 0, 560, 290, 1440, 860, 0x0040)
        time.sleep(0.8)
        left, top, right, bottom = window_rect(hwnd)

        # 5. collapse the inspector via its header button
        click(right - 32, top + 84)
        time.sleep(0.6)
        shot("05-collapsed")

        # 6. expand again through the edge strip
        click(right - 14, top + 300)
        time.sleep(0.6)
        shot("06-expanded")

        # 7. navigate to refinement
        click(left + 90, top + 212)
        time.sleep(1.0)
        shot("07-refinement")

        # 8. drag the signed Midline Align slider off zero
        drag(right - 210, top + 475, right - 130, top + 475)
        time.sleep(0.5)
        shot("08-slider-dragged")

        # 9. double-click the same slider track to reset
        click(right - 180, top + 475, double=True)
        time.sleep(0.6)
        shot("09-slider-reset")

        # 10. drag the slider once more so the appearance is dirty for the
        # close test, while its position is still known
        drag(right - 210, top + 475, right - 130, top + 475)
        time.sleep(0.5)

        # 11. wheel-scroll the inspector downward
        wheel(right - 180, top + 500, -120)
        time.sleep(0.3)
        shot("10-scrolled-one-notch")

        # 12. close via the caption close button: the dirty appearance should
        # raise the themed unsaved dialog
        click(right - 34, top + 30)
        time.sleep(1.2)
        shot("11-unsaved-dialog")

        print("done; portal still running:", proc.poll() is None)
        return 0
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
        # Probe-written defaults are removed so nothing the probe persisted survives.
        for candidate in (prefs, prefs + ".bak"):
            if os.path.exists(candidate) and candidate not in moved:
                os.remove(candidate)


if __name__ == "__main__":
    sys.exit(main())
