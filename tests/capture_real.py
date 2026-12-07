"""Capture FLUXFORM's real window rendering via PrintWindow (works even when occluded).
Usage: python tests/capture_real.py <exe> <outfolder> [waitSeconds] [--launch|--attach]
"""
import sys, os, time, subprocess, ctypes
from ctypes import wintypes

def find_fluxform_windows():
    user32 = ctypes.windll.user32
    found = []
    WNDENUMPROC = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
    def callback(hwnd, lparam):
        if user32.IsWindowVisible(hwnd):
            length = user32.GetWindowTextLengthW(hwnd)
            if length:
                buf = ctypes.create_unicode_buffer(length + 1)
                user32.GetWindowTextW(hwnd, buf, length + 1)
                if buf.value.startswith('FLUXFORM'):
                    found.append((hwnd, buf.value))
        return True
    user32.EnumWindows(WNDENUMPROC(callback), 0)
    return found

def capture_window(hwnd, path):
    user32 = ctypes.windll.user32
    gdi32 = ctypes.windll.gdi32
    rect = wintypes.RECT()
    user32.GetWindowRect(hwnd, ctypes.byref(rect))
    w, h = rect.right - rect.left, rect.bottom - rect.top
    hwnd_dc = user32.GetWindowDC(hwnd)
    mem_dc = gdi32.CreateCompatibleDC(hwnd_dc)
    bitmap = gdi32.CreateCompatibleBitmap(hwnd_dc, w, h)
    gdi32.SelectObject(mem_dc, bitmap)
    # PW_RENDERFULLCONTENT = 2 captures the true composited content.
    result = user32.PrintWindow(hwnd, mem_dc, 2)
    if not result:
        result = user32.PrintWindow(hwnd, mem_dc, 0)
    from PIL import Image
    import struct
    class BITMAPINFOHEADER(ctypes.Structure):
        _fields_ = [('biSize', wintypes.DWORD), ('biWidth', wintypes.LONG),
            ('biHeight', wintypes.LONG), ('biPlanes', wintypes.WORD),
            ('biBitCount', wintypes.WORD), ('biCompression', wintypes.DWORD),
            ('biSizeImage', wintypes.DWORD), ('biXPelsPerMeter', wintypes.LONG),
            ('biYPelsPerMeter', wintypes.LONG), ('biClrUsed', wintypes.DWORD),
            ('biClrImportant', wintypes.DWORD)]
    bmi = BITMAPINFOHEADER()
    bmi.biSize = ctypes.sizeof(BITMAPINFOHEADER)
    bmi.biWidth = w
    bmi.biHeight = -h
    bmi.biPlanes = 1
    bmi.biBitCount = 32
    buf = (ctypes.c_byte * (w * h * 4))()
    gdi32.GetDIBits(mem_dc, bitmap, 0, h, buf, ctypes.byref(bmi), 0)
    img = Image.frombuffer('RGBA', (w, h), bytes(buf), 'raw', 'BGRA', 0, 1)
    img = img.convert('RGB')
    img.save(path)
    gdi32.DeleteObject(bitmap)
    gdi32.DeleteDC(mem_dc)
    user32.ReleaseDC(hwnd, hwnd_dc)
    return result != 0, w, h

def main():
    exe, out = sys.argv[1], sys.argv[2]
    wait = float(sys.argv[3]) if len(sys.argv) > 3 else 12
    os.makedirs(out, exist_ok=True)
    proc = None
    if exe != '--attach':
        proc = subprocess.Popen([exe], cwd=os.path.dirname(exe))
    time.sleep(wait)
    try:
        wins = find_fluxform_windows()
        print('found windows:', [(t) for _, t in wins])
        for i, (hwnd, title) in enumerate(wins):
            name = 'realwindow' if i == 0 else 'realwindow%d' % i
            ok, w, h = capture_window(hwnd, os.path.join(out, name + '.png'))
            print('captured', name, ok, w, 'x', h)
    finally:
        if proc is not None:
            try:
                proc.terminate()
            except Exception:
                pass

if __name__ == '__main__':
    main()
