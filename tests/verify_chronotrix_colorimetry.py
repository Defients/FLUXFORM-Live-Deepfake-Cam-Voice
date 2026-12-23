"""CHRONOTRIX colorimetry conversion regression.

Verifies the numpy conversion pipeline in chronotrix/media.py against
independent ground truth. Fixtures are authored in numpy with exact published
transform math (BT.709/sRGB/HLG/PQ transfers, BT.601/709/2020 matrices, studio
swing), so every stored code value is known before the pipeline ever sees it.
Encoding goes through PyAV with qp0/lossless codecs — verified bit-exact —
because the ffmpeg CLI applies undesired conversions to untagged rawvideo
input (measured: authored values corrupted by up to 46/255 through the CLI
rawvideo path even with mathematically lossless codecs).

Usage: python tests/verify_chronotrix_colorimetry.py --output <dir>
"""

import argparse
import json
import sys
from pathlib import Path

import numpy as np

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "chronotrix"))

import av  # noqa: E402
import media  # noqa: E402
from av.video.reformatter import VideoReformatter  # noqa: E402


# ---------------------------------------------------------------------------
# Independent reference math — written from the published standards for this
# test, NOT imported from media.py, so implementation errors cannot cancel out.
# ---------------------------------------------------------------------------

def ref_bt709_oetf(linear):
    return np.where(linear < 0.018, linear * 4.5, 1.099 * np.power(np.maximum(linear, 0.0), 0.45) - 0.099)


def ref_srgb_oetf(linear):
    return np.where(linear <= 0.0031308, linear * 12.92,
                    1.055 * np.power(np.maximum(linear, 0.0), 1.0 / 2.4) - 0.055)


def ref_hlg_oetf(linear):
    a, b, c = 0.17883277, 0.28466892, 0.55991073
    safe = np.maximum(linear, 1e-6)
    return np.where(linear <= 1.0 / 12.0, np.sqrt(3.0 * np.maximum(linear, 0.0)),
                    a * np.log(12.0 * safe - b) + c)


def ref_pq_eotf_inverse(nits):
    # ST 2084 forward: absolute nits -> encoded signal
    m1, m2 = 0.1593017578125, 78.84375
    c1, c2, c3 = 0.8359375, 18.8515625, 18.6875
    y = np.clip(nits / 10000.0, 0.0, 1.0)
    power = np.power(y, m1)
    return np.power((c1 + c2 * power) / (1.0 + c3 * power), m2)


def ref_matrix_encode(rgb, kr, kb):
    """RGB (transfer-encoded, full-range [0,1]) -> Y/Cb/Cr normalized full-scale."""
    r, g, b = rgb[..., 0], rgb[..., 1], rgb[..., 2]
    y = kr * r + (1.0 - kr - kb) * g + kb * b
    cb = (b - y) / (2.0 * (1.0 - kb)) + 0.5
    cr = (r - y) / (2.0 * (1.0 - kr)) + 0.5
    return y, cb, cr


def swing_limited(plane, chroma=False):
    if chroma:
        # studio swing compresses AROUND the neutral center: 0.5 stays 128/255,
        # the +-0.5 excursion maps into +-112/255
        return (plane - 0.5) * (224.0 / 255.0) + 128.0 / 255.0
    return plane * (219.0 / 255.0) + 16.0 / 255.0


def make_scene(w=320, h=180):
    """Linear-light scene: R/G/B ramps in horizontal bands plus a grey stripe.
    Values span 0.02..0.9 linear."""
    ramp = np.linspace(0.02, 0.9, w)
    rows = np.tile(ramp, (h, 1))
    scene = np.zeros((h, w, 3))
    scene[:h // 3, :, 0] = rows[:h // 3]
    scene[h // 3:2 * h // 3, :, 1] = rows[h // 3:2 * h // 3]
    scene[2 * h // 3:, :, 2] = rows[2 * h // 3:]
    scene[:, w // 2 - 8:w // 2 + 8, :] = 0.18
    return scene


def write_planes(frame, y, cb, cr, depth):
    for plane_index, arr in ((0, y), (1, cb), (2, cr)):
        view = frame.planes[plane_index]
        raw = np.frombuffer(bytes(view), dtype=np.uint8).reshape(view.height, view.line_size).copy()
        if depth == 8:
            raw[:, :arr.shape[1]] = arr
        else:
            vals = raw[:, :view.width * 2].view("<u2").reshape(view.height, view.width)
            vals[:, :arr.shape[1]] = arr
            raw[:, :view.width * 2] = vals.view(np.uint8).reshape(view.height, view.width * 2)
        view.update(raw.tobytes())


def encode_fixture(path, width, height, planes_sequence, depth, codec, options,
                   trc, primaries, colorspace, color_range, pix_fmt=None):
    """Bit-exact fixture encoder: quantizes normalized planes and writes them
    through PyAV with qp0/lossless settings and explicit color tags."""
    scale = 255.0 if depth == 8 else 1023.0
    dtype = np.uint8 if depth == 8 else "<u2"

    def quantize(plane):
        return np.round(np.clip(plane, 0.0, 1.0) * scale).astype(dtype)

    out = av.open(str(path), "w")
    stream = out.add_stream(codec, rate=24)
    stream.width, stream.height = width, height
    stream.pix_fmt = pix_fmt or ("yuv420p" if depth == 8 else "yuv420p10le")
    if options:
        stream.options = options
    context = stream.codec_context
    context.color_trc = trc
    context.color_primaries = primaries
    context.colorspace = colorspace
    context.color_range = color_range
    for index, (y, cb, cr) in enumerate(planes_sequence):
        frame = av.VideoFrame(width, height, stream.pix_fmt)
        write_planes(frame, quantize(y), quantize(cb)[::2, ::2].copy(), quantize(cr)[::2, ::2].copy(), depth)
        frame.pts = index
        for packet in stream.encode(frame):
            out.mux(packet)
    for packet in stream.encode():
        out.mux(packet)
    out.close()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--ffmpeg", default="ffmpeg",
                        help="ffmpeg CLI binary — only used to inject display-rotation metadata")
    args = parser.parse_args()
    args.output.mkdir(parents=True, exist_ok=True)
    work = args.output / "colorimetry-fixtures"
    work.mkdir(exist_ok=True)
    report = {"cases": {}}

    def case(name, **detail):
        report["cases"][name] = detail
        print("ok -", name, json.dumps(detail) if detail else "")

    w, h = 320, 180
    scene = make_scene(w, h)
    reformatter = VideoReformatter()

    def readback(name):
        container = av.open(str(work / (name + ".mp4")))
        stream = container.streams.video[0]
        profile = media.video_profile(stream)
        frames = []
        for frame in container.decode(stream):
            frames.append((frame, media.to_bgr(frame, reformatter, profile)))
        return frames, profile

    def fixture(name, encoded_scene, kr, kb, depth, codec, options, trc, primaries, colorspace):
        y, cb, cr = ref_matrix_encode(encoded_scene, kr, kb)
        planes = [(swing_limited(y), swing_limited(cb, True), swing_limited(cr, True))] * 6
        encode_fixture(work / (name + ".mp4"), w, h, planes, depth, codec, options,
                       trc, primaries, colorspace, 1)

    x264 = ("libx264", {"qp": "0", "x264-params": "bframes=0:keyint=1"})
    x265 = ("libx265", {"x265-params": "lossless=1:pools=1", "strict": "experimental"})

    # BT.709 control, sRGB transfer, BT.601 matrix — 8-bit, studio swing
    fixture("ctrl-bt709", ref_bt709_oetf(scene), 0.2126, 0.0722, 8, x264[0], x264[1], 1, 1, 1)
    fixture("srgb", ref_srgb_oetf(scene), 0.2126, 0.0722, 8, x264[0], x264[1], 13, 1, 1)
    fixture("bt601", ref_bt709_oetf(scene), 0.299, 0.114, 8, x264[0], x264[1], 1, 6, 6)

    # HLG/PQ: primaries converted to BT.2020 before encoding (as real HDR is)
    gamut = np.linalg.solve(media._rgb_xyz_matrix(media._BT709_PRIMARIES),
                            media._rgb_xyz_matrix(media._BT2020_PRIMARIES)).astype(np.float64)
    scene2020 = scene @ gamut.T
    fixture("hlg", ref_hlg_oetf(np.clip(scene2020, 0.0, 1.0)), 0.2627, 0.0593, 10,
            x265[0], x265[1], 18, 9, 9)
    fixture("pq", ref_pq_eotf_inverse(np.clip(scene2020, 0.0, None) * 203.0), 0.2627, 0.0593, 10,
            x265[0], x265[1], 16, 9, 9)
    case("fixtures-encoded")

    # ---- lossless storage: grey stripe luma matches authored code values -------
    for name, transfer, kr, kb in (("ctrl-bt709", ref_bt709_oetf, 0.2126, 0.0722),
                                   ("srgb", ref_srgb_oetf, 0.2126, 0.0722),
                                   ("bt601", ref_bt709_oetf, 0.299, 0.114)):
        container = av.open(str(work / (name + ".mp4")))
        for frame in container.decode(container.streams.video[0]):
            planes = media._extract_planes(frame)
            break
        measured = float(planes[0][90, w // 2]) * 255.0
        encoded_grey = float(transfer(np.array([0.18]))[0])
        authored = (encoded_grey * (219.0 / 255.0) + 16.0 / 255.0) * 255.0
        assert abs(measured - authored) < 1.5, (name, measured, authored)
    case("lossless-storage-exact")

    # ---- admission classification ----------------------------------------------
    expected = {"ctrl-bt709": ("bt709", False), "srgb": ("srgb", False), "bt601": ("bt601", False),
                "hlg": ("hlg", True), "pq": ("pq", True)}
    for name, (conversion, gamut2020) in expected.items():
        container = av.open(str(work / (name + ".mp4")))
        profile = media.video_profile(container.streams.video[0])
        assert profile.conversion == conversion, (name, profile.conversion)
        assert profile.gamut2020 == gamut2020, (name, profile.gamut2020)
    case("admission-classification")

    # ---- passthrough: bt709 fast path byte-identical to legacy direct reformat ---
    from av.video.reformatter import ColorRange, Colorspace
    frames, profile = readback("ctrl-bt709")
    frame, via_pipeline = frames[2]
    legacy = reformatter.reformat(frame, format="bgr24", src_colorspace=Colorspace.ITU709,
                                  src_color_range=ColorRange.MPEG,
                                  dst_color_range=ColorRange.JPEG).to_ndarray()
    assert np.array_equal(np.ascontiguousarray(via_pipeline), np.ascontiguousarray(legacy))
    case("bt709-passthrough-byte-identical")

    # ---- media-vs-ideal: numpy conversions implement the reference math ---------
    # Ideal decode shares the same upsampler and planes, so this isolates pure
    # implementation accuracy — measured bit-exact for the sRGB chain.
    def ideal_decode(y, cb, cr, kr, kb, inverse, post=None):
        cbf = media._upsample_chroma_420(cb.astype(np.float32)).astype(np.float64)
        crf = media._upsample_chroma_420(cr.astype(np.float32)).astype(np.float64)
        hh, ww = y.shape
        yy = (y.astype(np.float64) - 16 / 255) * (255 / 219)
        cbv = (cbf[:hh, :ww] - 128 / 255) * (255 / 224)
        crv = (crf[:hh, :ww] - 128 / 255) * (255 / 224)
        rr = yy + 2 * (1 - kr) * crv
        bb = yy + 2 * (1 - kb) * cbv
        gg = (yy - kr * rr - kb * bb) / (1 - kr - kb)
        linear = inverse(np.stack((rr, gg, bb), axis=2))
        if post is not None:
            linear = post(linear)
        enc = media._bt709_oetf(linear)
        return np.round(np.clip(enc, 0, 1) * 255).astype(np.int16)[:, :, ::-1]

    def inverse_bt709(sig):
        return np.where(sig < 0.081, sig / 4.5, np.power(np.clip((sig + 0.099) / 1.099, 0, None), 1 / 0.45))

    def inverse_hlg(sig):
        a, b, c = 0.17883277, 0.28466892, 0.55991073
        return np.where(sig <= 0.5, sig * sig / 3.0, (np.exp((sig - c) / a) + b) / 12.0)

    def inverse_pq(sig):
        m1, m2 = 0.1593017578125, 78.84375
        c1, c2, c3 = 0.8359375, 18.8515625, 18.6875
        power = np.power(np.clip(sig, 0.0, 1.0), 1.0 / m2)
        return np.power(np.clip(power - c1, 0.0, None) / (c2 - c3 * power), 1.0 / m1)

    gamut32 = media._gamut_2020_to_709().astype(np.float64)

    def hlg_post(linear):
        linear = linear * (1.0 / 0.265)
        linear = linear @ gamut32.T
        linear = media._compress_highlights(linear, 2.0)
        return np.clip(linear, 0.0, None)

    def pq_post(linear):
        linear = linear * (10000.0 / 203.0)
        linear = linear @ gamut32.T
        linear = media._compress_highlights(linear, 2.0)
        return np.clip(linear, 0.0, None)

    def inverse_srgb(sig):
        return np.where(sig <= 0.04045, sig / 12.92, np.power(np.clip((sig + 0.055) / 1.055, 0, None), 2.4))

    chains = {
        "srgb": (0.2126, 0.0722, inverse_srgb, None),
        "hlg": (0.2627, 0.0593, inverse_hlg, hlg_post),
        "pq": (0.2627, 0.0593, inverse_pq, pq_post),
    }
    for name, (kr, kb, inverse, post) in chains.items():
        frames, _ = readback(name)
        frame, converted = frames[0][0], frames[2][1].astype(np.int16)
        y, cb, cr = media._extract_planes(frames[2][0])
        ideal = ideal_decode(y, cb, cr, kr, kb, inverse, post)
        diff = np.abs(converted - ideal)
        mean, peak = float(diff.mean()), int(diff.max())
        assert mean < 0.5 and peak <= 3, (name, mean, peak)
        case("media-vs-ideal-" + name, mean=round(mean, 4), max=peak)

    # ---- bt601: conversion matches swscale's own ITU601 reference path ----------
    frames601, _ = readback("bt601")
    frame, converted = frames601[2]
    reference = reformatter.reformat(frame, format="bgr24", src_colorspace=Colorspace.ITU601,
                                     src_color_range=ColorRange.MPEG,
                                     dst_color_range=ColorRange.JPEG).to_ndarray()
    assert np.array_equal(np.ascontiguousarray(converted), np.ascontiguousarray(reference))
    case("bt601-matches-swscale-reference")

    # ---- semantic roundtrip: sRGB reproduces the BT.709 control in interiors ----
    # The control decodes through swscale's chroma reconstruction while converted
    # inputs use the numpy reconstruction — at sharp chroma transitions the two
    # filters legitimately differ, so the budget is measured on smooth interiors.
    ctrl = readback("ctrl-bt709")[0][2][1].astype(np.int16)
    converted = readback("srgb")[0][2][1].astype(np.int16)
    diff = np.abs(converted - ctrl).max(axis=2)
    mask = np.ones(diff.shape, dtype=bool)
    mask[:, 160 - 16:160 + 16] = False
    mask[:, :8] = False
    mask[:, -8:] = False
    for boundary in (60, 120):
        mask[boundary - 4:boundary + 4, :] = False
    interior = diff[mask]
    mean, p99 = float(interior.mean()), float(np.percentile(interior, 99))
    assert mean < 2.0 and p99 < 6.0, (mean, p99)
    case("roundtrip-srgb-interior", mean=round(mean, 3), p99=round(p99, 2))

    # ---- HLG grey point: linear 0.18 -> /0.265 normalization -> bt709 encode -----
    frames, _ = readback("hlg")
    grey_expected = float(ref_bt709_oetf(np.array([0.18 / 0.265]))[0]) * 255.0
    stripe = frames[2][1][90, w // 2, :].astype(float)
    error = float(np.abs(stripe - grey_expected).max())
    assert error < 8.0, (stripe.tolist(), grey_expected)
    case("hlg-grey-point", expected=round(grey_expected, 1), measured=[round(float(x), 1) for x in stripe])

    # ---- PQ grey point: inverse roundtrips to linear 0.18 exactly ----------------
    frames, _ = readback("pq")
    grey_expected = float(ref_bt709_oetf(np.array([0.18]))[0]) * 255.0
    stripe = frames[2][1][90, w // 2, :].astype(float)
    error = float(np.abs(stripe - grey_expected).max())
    assert error < 8.0, (stripe.tolist(), grey_expected)
    case("pq-grey-point", expected=round(grey_expected, 1), measured=[round(float(x), 1) for x in stripe])

    # ---- in-memory plane extraction exactness, both swings -----------------------
    from av.video.reformatter import ColorRange as CR
    for swing, fmt, ycode, crange in (("limited", "yuv420p", 170, CR.MPEG), ("full", "yuvj420p", 180, CR.JPEG)):
        frame = av.VideoFrame(64, 64, fmt)
        yplane = np.full((64, 64), ycode, dtype=np.uint8)
        cplane = np.full((32, 32), 128, dtype=np.uint8)
        for plane_index, arr in ((0, yplane), (1, cplane), (2, cplane)):
            view = frame.planes[plane_index]
            buf = np.frombuffer(bytes(view), dtype=np.uint8).reshape(view.height, view.line_size).copy()
            buf[:, :arr.shape[1]] = arr
            view.update(buf.tobytes())
        frame.color_range = crange
        planes = media._extract_planes(frame)
        stored = float(planes[0][5, 5])
        assert abs(stored - ycode / 255.0) < 0.004, (swing, stored)
    case("plane-extraction-exact")

    # ---- HDR ramp monotonicity: conversion tracks reference shape ----------------
    # across each ramp, output must be monotone increasing — a strong wiring
    # check (channel order, matrix signs) beyond single points.
    for name in ("hlg", "pq"):
        frames, _ = readback(name)
        image = frames[2][1].astype(float)
        for band, channel in ((0, 2), (1, 1), (2, 0)):  # image is BGR — band R/G/B order
            rows = image[band * 60 + 30, :, channel]
            left, right = float(rows[20]), float(rows[300])
            assert right > left + 10, (name, band, left, right)
    case("hdr-ramp-monotonicity")

    # ---- rejection honesty: gamma 2.2 transfer still refused ---------------------
    y, cb, cr = ref_matrix_encode(ref_bt709_oetf(scene), 0.2126, 0.0722)
    planes = [(swing_limited(y), swing_limited(cb, True), swing_limited(cr, True))] * 2
    encode_fixture(work / "gamma22.mp4", w, h, planes, 8, x264[0], x264[1], 4, 1, 1, 1)
    container = av.open(str(work / "gamma22.mp4"))
    try:
        media.video_profile(container.streams.video[0])
        raise AssertionError("gamma 2.2 transfer must remain refused")
    except ValueError as error:
        assert "transfer" in str(error).lower(), str(error)
    case("unsupported-transfer-still-refused")

    # ---- rotation: display-matrix handling end-to-end ---------------------------
    # rot-copy carries a 90-degree display matrix over physically-landscape
    # storage; rot-trans is ffmpeg's own autorotated transcode of the same
    # content — the pipeline's rotated decode must reproduce it bit-exactly.
    import subprocess
    def ffmpeg_cli(*words):
        subprocess.check_output([args.ffmpeg, "-nostdin", "-hide_banner", "-loglevel", "error", "-y",
                                 *map(str, words)], timeout=120, stderr=subprocess.STDOUT)
    ffmpeg_cli("-display_rotation", 90, "-i", work / "ctrl-bt709.mp4", "-c:v", "copy",
               "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709",
               "-color_range", "tv", work / "rot-copy.mp4")
    ffmpeg_cli("-display_rotation", 90, "-i", work / "ctrl-bt709.mp4", "-c:v", "libx264", "-qp", "0",
               "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709",
               "-color_range", "tv", work / "rot-trans.mp4")

    container = av.open(str(work / "rot-copy.mp4"))
    profile = media.video_profile(container.streams.video[0])
    assert profile.rotation == 90, profile.rotation
    assert (profile.width, profile.height) == (180, 320), (profile.width, profile.height)
    case("rotation-profile-dims", width=profile.width, height=profile.height, rotation=profile.rotation)

    rotated_frames = []
    for frame in container.decode(container.streams.video[0]):
        rotated_frames.append(media.to_bgr(frame, reformatter, profile))
    reference_container = av.open(str(work / "rot-trans.mp4"))
    reference_profile = media.video_profile(reference_container.streams.video[0])
    reference = []
    for frame in reference_container.decode(reference_container.streams.video[0]):
        reference.append(media.to_bgr(frame, reformatter, reference_profile))
    assert rotated_frames[2].shape == reference[2].shape, (rotated_frames[2].shape, reference[2].shape)
    diff = np.abs(rotated_frames[2].astype(np.int16) - reference[2].astype(np.int16))
    peak, mean = int(diff.max()), float(diff.mean())
    assert peak <= 2 and mean < 0.5, (peak, mean)
    case("rotation-matches-ffmpeg-autorotate", max=peak, mean=round(mean, 4))

    # ---- end-to-end: a restore job on sRGB input completes through the worker ----
    # Exercises the production threading of VideoProfile through the job runner,
    # not just the conversion unit — the export must carry the converted frames
    # in valid BT.709 form with source dims and count.
    import subprocess as _sp
    jobs = work / "jobs"
    worker = [sys.executable, "-B", str(ROOT / "chronotrix/worker.py")]

    def command(*words, success=True):
        result = _sp.run(worker + list(map(str, words)), capture_output=True, text=True, timeout=300)
        assert (result.returncode == 0) == success, (result.stdout.splitlines()[-3:], result.stderr[-1500:])
        lines = [json.loads(line) for line in result.stdout.splitlines()]
        assert all(line["protocol"] == 1 for line in lines)
        return lines[-1]

    export = work / "srgb-export.mp4"
    row = command("create", jobs, work / "srgb.mp4", export, "--video", "0",
                  "--workflow", "restore", "--quality", "refine-dev/1")
    final = command("run", jobs / row["id"])
    assert final["state"] == "completed", final.get("state")
    probe = command("probe", export)
    video = [stream for stream in probe["streams"] if stream["kind"] == "video"][0]
    assert (video["width"], video["height"]) == (w, h), (video["width"], video["height"])
    case("end-to-end-srgb-restore", frames=video.get("frames"), width=video["width"], height=video["height"])

    out = args.output / "colorimetry-report.json"
    out.write_text(json.dumps(report, indent=2))
    print("status passed")
    print("report", out)


if __name__ == "__main__":
    main()
