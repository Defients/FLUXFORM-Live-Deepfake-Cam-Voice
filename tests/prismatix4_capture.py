"""PRISMATIX IV window capture helper (PrintWindow, occlusion independent).

usage: prismatix4_capture.py <exe> <out.png> [--wait S] [--size WxH] [--keys SEQ] [--env K=V ...]
Launches the exe, waits, optionally resizes the outer window, sends optional
keystrokes, captures the real window rendering, then closes the process.
"""
import ctypes, ctypes.wintypes, os, subprocess, sys, time
from PIL import Image
user32 = ctypes.windll.user32; gdi32 = ctypes.windll.gdi32
user32.SetProcessDPIAware()

def windows_for(pid):
    found = []
    cb_t = ctypes.WINFUNCTYPE(ctypes.c_bool, ctypes.c_void_p, ctypes.c_void_p)
    def cb(hwnd, _):
        p = ctypes.wintypes.DWORD()
        user32.GetWindowThreadProcessId(hwnd, ctypes.byref(p))
        if p.value == pid and user32.IsWindowVisible(hwnd):
            n = user32.GetWindowTextLengthW(hwnd)
            buf = ctypes.create_unicode_buffer(n + 1); user32.GetWindowTextW(hwnd, buf, n + 1)
            if buf.value.startswith("FLUXFORM  /"): found.append(hwnd)
        return True
    user32.EnumWindows(cb_t(cb), 0)
    return found

def capture(hwnd, out):
    r = ctypes.wintypes.RECT(); user32.GetWindowRect(hwnd, ctypes.byref(r))
    w, h = r.right - r.left, r.bottom - r.top
    hdc = user32.GetWindowDC(hwnd); mem = gdi32.CreateCompatibleDC(hdc)
    bmp = gdi32.CreateCompatibleBitmap(hdc, w, h); old = gdi32.SelectObject(mem, bmp)
    user32.PrintWindow(hwnd, mem, 2)
    class BIH(ctypes.Structure):
        _fields_ = [("biSize", ctypes.c_uint32), ("biWidth", ctypes.c_int32), ("biHeight", ctypes.c_int32),
                    ("biPlanes", ctypes.c_uint16), ("biBitCount", ctypes.c_uint16), ("biCompression", ctypes.c_uint32),
                    ("biSizeImage", ctypes.c_uint32), ("a", ctypes.c_int32), ("b", ctypes.c_int32), ("c", ctypes.c_uint32), ("d", ctypes.c_uint32)]
    bi = BIH(); bi.biSize = ctypes.sizeof(BIH); bi.biWidth = w; bi.biHeight = -h; bi.biPlanes = 1; bi.biBitCount = 32
    buf = (ctypes.c_byte * (w * h * 4))()
    gdi32.GetDIBits(mem, bmp, 0, h, buf, ctypes.byref(bi), 0)
    gdi32.SelectObject(mem, old); gdi32.DeleteObject(bmp); gdi32.DeleteDC(mem); user32.ReleaseDC(hwnd, hdc)
    Image.frombuffer("RGBA", (w, h), bytes(buf), "raw", "BGRA", 0, 1).convert("RGB").save(out)
    return w, h

def main(argv):
    exe, out = argv[0], argv[1]
    wait, size, env = 8.0, None, dict(os.environ)
    i = 2
    while i < len(argv):
        if argv[i] == "--wait": wait = float(argv[i + 1]); i += 2
        elif argv[i] == "--size": size = tuple(int(x) for x in argv[i + 1].split("x")); i += 2
        elif argv[i] == "--env": k, v = argv[i + 1].split("=", 1); env[k] = v; i += 2
        else: i += 1
    proc = subprocess.Popen([exe], env=env)
    hwnd = None
    deadline = time.time() + 30
    while time.time() < deadline and hwnd is None:
        found = windows_for(proc.pid)
        if found: hwnd = found[0]
        else: time.sleep(0.3)
    if hwnd is None: print("no window"); proc.kill(); return 1
    if size:
        user32.SetWindowPos(hwnd, 0, 60, 60, size[0], size[1], 0x0004)
    time.sleep(wait)
    print("captured", capture(hwnd, out))
    user32.PostMessageW(hwnd, 0x0010, 0, 0)
    try: proc.wait(10)
    except Exception: proc.kill()
    return 0

if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
