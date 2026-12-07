"""One-Hz device-wide samples from the installed NVIDIA driver (no extra package)."""
import ctypes
import os
from collections import deque

from .fluxscope import distribution


class _Memory(ctypes.Structure):
    _fields_ = [(k, ctypes.c_ulonglong) for k in ("total", "free", "used")]


class _Use(ctypes.Structure):
    _fields_ = [(k, ctypes.c_uint) for k in ("gpu", "memory")]


def working_set_mib():
    """Current process working set, when the host exposes it."""
    if os.name != "nt":
        return None
    class Counters(ctypes.Structure):
        _fields_ = [("cb", ctypes.c_uint32), ("faults", ctypes.c_uint32)] + [
            (key, ctypes.c_size_t) for key in
            ("peak", "working", "peak_paged", "paged", "peak_nonpaged", "nonpaged", "page", "peak_page")]
    counters = Counters()
    counters.cb = ctypes.sizeof(counters)
    process = ctypes.c_void_p(-1)
    if ctypes.windll.psapi.GetProcessMemoryInfo(process, ctypes.byref(counters), counters.cb):
        return counters.working / 2**20
    return None


class DeviceSamples:
    def __init__(self):
        self.lib = None
        self.samples = deque(maxlen=14401)
        self.next = 0
        self.reason = None
        try:
            lib = ctypes.CDLL("nvml.dll" if os.name == "nt" else "libnvidia-ml.so.1")
            if lib.nvmlInit_v2() != 0:
                raise RuntimeError("NVML initialization failed")
            self.lib = lib
            self.device = ctypes.c_void_p()
            # Resolve the CUDA device by PCI bus rather than assuming NVML order.
            import torch
            props = torch.cuda.get_device_properties(torch.cuda.current_device())
            pci = getattr(props, "pci_bus_id", None)
            if isinstance(pci, str):
                code = lib.nvmlDeviceGetHandleByPciBusId_v2(pci.encode("ascii"), ctypes.byref(self.device))
            else:
                count = ctypes.c_uint()
                code = lib.nvmlDeviceGetCount_v2(ctypes.byref(count))
                if code or count.value != 1:
                    raise RuntimeError("CUDA/NVML device mapping unavailable")
                code = lib.nvmlDeviceGetHandleByIndex_v2(0, ctypes.byref(self.device))
            if code:
                raise RuntimeError("NVML device unavailable")
        except (AttributeError, OSError, RuntimeError) as exc:
            self.reason = str(exc)
            self.close()

    def sample(self, now):
        if self.lib is None or now < self.next:
            return
        self.next = now + 1
        util, mem, temp, clock = _Use(), _Memory(), ctypes.c_uint(), ctypes.c_uint()
        lib, gpu, ref = self.lib, self.device, ctypes.byref
        self.samples.append({
            "gpu_percent": util.gpu if lib.nvmlDeviceGetUtilizationRates(gpu, ref(util)) == 0 else None,
            "used_mib": mem.used / 2**20 if lib.nvmlDeviceGetMemoryInfo(gpu, ref(mem)) == 0 else None,
            "temp_c": temp.value if lib.nvmlDeviceGetTemperature(gpu, 0, ref(temp)) == 0 else None,
            "sm_mhz": clock.value if lib.nvmlDeviceGetClockInfo(gpu, 1, ref(clock)) == 0 else None,
        })

    def report(self):
        return dict(unavailable=self.reason, samples=len(self.samples),
                    metrics={key: distribution([s[key] for s in self.samples if s[key] is not None])
                             for key in ("gpu_percent", "used_mib", "temp_c", "sm_mhz")})

    def close(self):
        if self.lib is not None:
            self.lib.nvmlShutdown()
            self.lib = None
