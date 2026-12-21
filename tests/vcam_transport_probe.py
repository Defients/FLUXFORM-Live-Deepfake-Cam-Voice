#!/usr/bin/env python3
"""User-mode probe replicating the FluxTransportReader logic exactly.
Prints transport state, heartbeat age, seqlock consistency, and whether the
media-source reader would consider the frame live."""
import ctypes, mmap, os, struct, sys, time

path = os.environ.get('FLUXFORM_VCAM_TRANSPORT') or os.path.expandvars(r'%ProgramData%\FLUXFORM\vcam\transport.bin')
qpc = ctypes.windll.kernel32.QueryPerformanceCounter
qpf = ctypes.windll.kernel32.QueryPerformanceFrequency
li = ctypes.c_longlong()
qpf(ctypes.byref(li)); freq = li.value

def sample():
    now = ctypes.c_longlong(); qpc(ctypes.byref(now))
    try:
        with open(path, 'rb') as f:
            mm = mmap.mmap(f.fileno(), 0, access=mmap.ACCESS_READ)
            hdr = mm[:128]
            seq, endseq = struct.unpack_from('<Q', hdr, 0)[0], struct.unpack_from('<Q', hdr, 96)[0]
            magic, ver, state, w, h, stride = struct.unpack_from('<IIIIII', hdr, 8)
            fnum, fden = struct.unpack_from('<II', hdr, 32)
            fseq, capq, hbq, hbf = struct.unpack_from('<QQQQ', hdr, 40)
            pid, flags = struct.unpack_from('<II', hdr, 72)
            payload = struct.unpack_from('<Q', hdr, 80)[0]
            px = mm[128:128+64]
            mm.close()
    except FileNotFoundError:
        return {'exists': False}
    qpc(ctypes.byref(now))
    age_ms = (now.value - hbq) * 1000.0 / hbf if hbf else None
    return {
        'exists': True, 'seq': seq, 'endseq': endseq, 'torn': seq != endseq or (seq & 1),
        'magic_ok': magic == 0x43564646, 'ver': ver, 'state': state, 'w': w, 'h': h,
        'stride': stride, 'fps': f'{fnum}/{fden}', 'hb_age_ms': round(age_ms, 1) if age_ms is not None else None,
        'hb_freq': hbf, 'pid': pid, 'flags': flags, 'payload_bytes': payload,
        'payload_sample_nonzero': any(px),
        'reader_would_emit_live': (seq == endseq and not (seq & 1) and magic == 0x43564646
            and state == 1 and age_ms is not None and age_ms <= 500 and stride == w * 3),
    }

n = int(sys.argv[1]) if len(sys.argv) > 1 else 3
for i in range(n):
    print(sample())
    if i + 1 < n: time.sleep(0.4)
