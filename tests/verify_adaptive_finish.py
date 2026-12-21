"""Adaptive finishing regression with tracked, procedural 720p skin."""
import numpy as np
from verify_cosmetrix import cosmetrix, fixture_landmarks

engine = cosmetrix.CosmetrixEngine()
points = fixture_landmarks()
base = np.full((720, 1280, 3), 120, np.uint8)
cheek = np.s_[380:405, 560:590]


def finish(camera, harmony=100, detail=0, session=1, t=1., source=base, landmarks=points):
    return engine.adaptive_finish(source.copy(), camera, landmarks, harmony, detail, session, t)


assert np.array_equal(finish(base + 10, 0), base)
warm = finish(base + np.array([3, 8, 16], np.uint8))
assert warm[cheek].mean(axis=(0, 1))[2] > warm[cheek].mean(axis=(0, 1))[0] > 120
assert np.array_equal(warm[:150], base[:150])
assert np.array_equal(warm[455, 640], base[455, 640])
assert finish(base - 20, t=1.02)[cheek].mean() > 120
assert finish(base - 20, t=1.04, session=2)[cheek].mean() < 120
assert np.array_equal(finish(base + 10, landmarks=None), base)
assert np.array_equal(finish(np.zeros_like(base)), base)
noise = np.random.default_rng(3).integers(-5, 6, (720, 1280, 1))
skin = (base + noise).astype(np.uint8)
soft = finish(base, 0, -100, source=skin)
sharp = finish(base, 0, 100, source=skin)
assert soft[cheek].std() < skin[cheek].std() < sharp[cheek].std()
assert np.array_equal(sharp, finish(base + 50, 0, 100, source=skin))
assert np.array_equal(finish(skin, 0, 100), base)
print("Adaptive finishing passed")
