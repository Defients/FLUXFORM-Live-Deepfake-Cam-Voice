"""Capture real FLUXFORM window renderings after navigating to workspaces.

Uses PrintWindow (true window rendering, occlusion-independent) plus
PostMessage mouse clicks at nav-row coordinates to switch workspaces.
"""
import ctypes
import os
import subprocess
import sys
import time

from PIL import Image

user32 = ctypes.windll.user32
gdi32 = ctypes.windll.gdi32

WM_LBUTTONDOWN = 0x0201
WM_LBUTTONUP = 0x0202
MK_LBUTTON = 0x0001


def find_window(title_fragment):
    result = []

    def callback(hwnd, extra):
        if user32.IsWindowVisible(hwnd):
            length = user32.GetWindowTextLengthW(hwnd)
            if length:
                buf = ctypes.create_unicode_buffer(length + 1)
                user32.GetWindowTextW(hwnd, buf, length + 1)
                if title_fragment.lower() in buf.value.lower():
                    result.append((hwnd, buf.value))
        return True

    callback_type = ctypes.WINFUNCTYPE(ctypes.c_bool, ctypes.c_void_p, ctypes.c_void_p)
    user32.EnumWindows(callback_type(callback), 0)
    return result


def print_window(hwnd, out_path):
    rect = ctypes.wintypes.RECT()
    user32.GetWindowRect(hwnd, ctypes.byref(rect))
    width = rect.right - rect.left
    height = rect.bottom - rect.top
    hdc_window = user32.GetWindowDC(hwnd)
    hdc_mem = gdi32.CreateCompatibleDC(hdc_window)
    bmp = gdi32.CreateCompatibleBitmap(hdc_window, width, height)
    old = gdi32.SelectObject(hdc_mem, bmp)
    ok = user32.PrintWindow(hwnd, hdc_mem, 2)

    class BITMAPINFOHEADER(ctypes.Structure):
        _fields_ = [("biSize", ctypes.c_uint32), ("biWidth", ctypes.c_int32),
                    ("biHeight", ctypes.c_int32), ("biPlanes", ctypes.c_uint16),
                    ("biBitCount", ctypes.c_uint16), ("biCompression", ctypes.c_uint32),
                    ("biSizeImage", ctypes.c_uint32), ("biXPelsPerMeter", ctypes.c_int32),
                    ("biYPelsPerMeter", ctypes.c_int32), ("biClrUsed", ctypes.c_uint32),
                    ("biClrImportant", ctypes.c_uint32)]

    bmi = BITMAPINFOHEADER()
    bmi.biSize = ctypes.sizeof(BITMAPINFOHEADER)
    bmi.biWidth = width
    bmi.biHeight = -height
    bmi.biPlanes = 1
    bmi.biBitCount = 32
    bmi.biCompression = 0
    buf = (ctypes.c_byte * (width * height * 4))()
    gdi32.GetDIBits(hdc_mem, bmp, 0, height, buf, ctypes.byref(bmi), 0)
    gdi32.SelectObject(hdc_mem, old)
    gdi32.DeleteObject(bmp)
    gdi32.DeleteDC(hdc_mem)
    user32.ReleaseDC(hwnd, hdc_window)
    if not ok:
        return False
    img = Image.frombuffer("RGBA", (width, height), bytes(buf), "raw", "BGRA", 0, 1).convert("RGB")
    img.save(out_path)
    return True


def click(hwnd, x, y):
    lparam = (y << 16) | x
    user32.PostMessageW(hwnd, WM_LBUTTONDOWN, MK_LBUTTON, lparam)
    time.sleep(0.05)
    user32.PostMessageW(hwnd, WM_LBUTTONUP, 0, lparam)


import ctypes.wintypes

def main():
    exe = sys.argv[1]
    outdir = sys.argv[2]
    os.makedirs(outdir, exist_ok=True)
    proc = subprocess.Popen([exe])
    deadline = time.time() + 10
    windows = []
    while time.time() < deadline:
        windows = find_window("FLUXFORM  /  PORTAL")
        if windows:
            break
        time.sleep(0.4)
    if not windows:
        print("no window found")
        return 1
    hwnd = windows[0][0]
    print("hwnd", hwnd)
    # Nav rows at x=90, rows ~40px pitch starting y~125+41*idx in client coords.
    nav_y = {"studio": 91, "avatars": 133, "refinement": 175, "capture": 217,
             "profiles": 259, "performance": 301, "output": 343, "settings": 385}
    order = ["refinement", "settings"]
    time.sleep(8)  # allow validation to settle
    for name in order:
        y = nav_y[name]
        # Convert client guess: nav occupies client x 0..184, y offset below header (61) + border.
        click(hwnd, 90, y)
        time.sleep(1.6)
        print_window(hwnd, os.path.join(outdir, "nav_" + name + ".png"))
        print("captured", name)
    try:
        proc.terminate()
    except Exception:
        pass
    return 0


if __name__ == "__main__":
    sys.exit(main())
