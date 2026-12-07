# Verifies the session state pill hugs its content instead of truncating.
import ctypes, os, shutil, subprocess, sys, time
from ctypes import wintypes
from PIL import ImageGrab

user32 = ctypes.windll.user32
OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "pill-probe")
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

def click(x, y):
    user32.SetCursorPos(x, y)
    time.sleep(0.08)
    user32.mouse_event(0x0002, 0, 0, 0, 0)
    user32.mouse_event(0x0004, 0, 0, 0, 0)
    time.sleep(0.35)

def shot(name):
    ImageGrab.grab(all_screens=True).save(os.path.join(OUT, name + ".png"))
    print("captured", name)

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
            if hwnd: break
        if not hwnd:
            print("portal not found"); return 2
        user32.SetWindowPos(hwnd, 0, 560, 290, 1440, 860, 0x0040)
        time.sleep(0.5)
        user32.keybd_event(0x12, 0, 0, 0)
        user32.keybd_event(0x12, 0, 2, 0)
        user32.SetForegroundWindow(hwnd)
        time.sleep(2.0)
        shot("01-offline-pill")
        # click Start camera (bottom-left workspace button) to drive a state change
        rect = wintypes.RECT()
        user32.GetWindowRect(hwnd, ctypes.byref(rect))
        click(rect.left + 205, rect.top + 762)
        time.sleep(2.5)
        shot("02-after-start-camera")
        click(rect.left + 382, rect.top + 762)
        time.sleep(2.5)
        shot("03-after-synthetic")
        print("done")
        return 0
    finally:
        try: proc.kill()
        except Exception: pass
        for candidate in moved:
            if os.path.exists(candidate + ".probe-backup"):
                if os.path.exists(candidate): os.remove(candidate)
                shutil.move(candidate + ".probe-backup", candidate)
        for candidate in (prefs, prefs + ".bak"):
            if os.path.exists(candidate) and candidate not in moved:
                os.remove(candidate)

if __name__ == "__main__":
    sys.exit(main())
