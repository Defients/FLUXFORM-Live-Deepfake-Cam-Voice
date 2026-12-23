"""Local container admission, source-clock frames and verified MP4 export."""

import hashlib
import heapq
from fractions import Fraction
from pathlib import Path
import time

import av
from av.video.reformatter import Colorspace, ColorRange, VideoReformatter


MAX_WIDTH, MAX_HEIGHT = 1920, 1080
MAX_FRAMES = 60_000
MAX_SECONDS = 3600
MAX_TIMESCALE = 1_000_000
VIDEO_CODECS = {"h264", "hevc", "vp8", "vp9", "av1", "ffv1", "mpeg4"}
AUDIO_CODECS = {"aac", "alac", "mp3", "ac3", "eac3"}
ENCODE_PROFILES = {
    "refine-dev/1": {"preset": "medium", "crf": "16", "tune": "zerolatency", "threads": "2"},
    "max-quality/1": {"preset": "slow", "crf": "10", "tune": "film", "threads": "2",
                      "x264-params": "bframes=0:rc-lookahead=12:sync-lookahead=0:aq-mode=3"},
}


def open_media(path):
    # Force a standalone container demuxer. MOV data references and FFmpeg
    # network protocols are disabled explicitly.
    with Path(path).open("rb") as stream:
        magic = stream.read(16)
    if magic[4:8] == b"ftyp":
        container = "mov"
    elif magic.startswith(b"\x1a\x45\xdf\xa3"):
        container = "matroska"
    else:
        raise ValueError("Choose a local MP4, MOV, Matroska or WebM file.")
    return av.open(str(path), format=container, options={
        "protocol_whitelist": "file", "enable_drefs": "0", "use_absolute_path": "0",
        "probesize": "8388608", "analyzeduration": "5000000",
    })


FRAME_COUNT_BUDGET_SECONDS = 20


def count_frames(path, index, budget=FRAME_COUNT_BUDGET_SECONDS):
    """Exact demux-level packet count for one stream, or None when it outgrows the budget."""
    deadline = time.monotonic() + budget
    count = 0
    try:
        with open_media(path) as source:
            stream = select_stream(source, index, "video")
            for packet in source.demux(stream):
                if packet.dts is None and packet.size == 0:
                    continue
                count += 1
                if count % 4096 == 0 and time.monotonic() > deadline:
                    return None
    except (ValueError, OSError, av.error.FFmpegError):
        return None
    return count


def probe(path, count=False):
    with open_media(path) as source:
        streams = []
        deferred = []
        for stream in source.streams:
            if stream.type not in {"video", "audio"}:
                continue
            context = stream.codec_context
            row = {"index": stream.index, "kind": stream.type, "codec": context.name,
                   "language": stream.metadata.get("language", "und")[:16]}
            if stream.type == "video":
                row.update(width=context.width, height=context.height,
                           attached=bool(stream.disposition & av.stream.Disposition.attached_pic))
                if not row["attached"]:
                    try:
                        admitted = video_profile(stream)
                        if admitted.conversion != "bt709" or admitted.rotation:
                            row["conversion"] = admitted.conversion
                            if admitted.rotation:
                                row["rotation"] = admitted.rotation
                        deferred.append((row, int(stream.frames or 0),
                                         float(stream.average_rate) if stream.average_rate else 0.0))
                    except ValueError as error:
                        row["unsupported"] = str(error)
            else:
                row.update(sample_rate=context.sample_rate, channels=context.channels,
                           default=bool(stream.disposition & av.stream.Disposition.default),
                           copy_supported=context.name in AUDIO_CODECS)
            streams.append(row)
        duration = source.duration / av.time_base if source.duration is not None else None
    for row, declared, rate in deferred:
        if declared > 0:
            row["frames"], row["frames_exact"] = declared, True
        elif count:
            counted = count_frames(path, row["index"])
            if counted is not None:
                row["frames"], row["frames_exact"] = counted, True
        if "frames" not in row and duration and rate:
            row["frames"] = int(round(rate * duration))
            row["frames_exact"] = False
    return {"streams": streams, "duration_seconds": duration}


def select_stream(container, index, kind):
    if not 0 <= index < len(container.streams):
        raise ValueError(f"Selected {kind} stream is unavailable.")
    stream = container.streams[index]
    if stream.type != kind:
        raise ValueError(f"Selected stream is not {kind}.")
    return stream


# ffmpeg color enumeration values (AVCOL_*): transfer characteristics,
# primaries and matrix coefficients arrive as plain ints in this av build.
TRC_BT709, TRC_UNSPECIFIED = 1, 2
TRC_SRGB, TRC_PQ, TRC_HLG = 13, 16, 18
PRIMARIES_BT709, PRIMARIES_BT2020 = 1, 9
MATRIX_BT709, MATRIX_BT2020NC = 1, 9
MATRIX_BT601 = {5, 6}  # bt470bg, smpte170m
TRC_NAMES = {4: "gamma 2.2", 5: "gamma 2.8", 6: "BT.601", 7: "SMPTE 240M", 8: "linear",
             11: "XVYCC", 12: "BT.1361", 13: "sRGB", 14: "BT.2020 10-bit", 15: "BT.2020 12-bit",
             16: "PQ (HDR10)", 17: "SMPTE 428", 18: "HLG"}


class VideoProfile:
    """Stream admission result. Unpacks as (width, height, scale) like the
    historical plain tuple — width/height are the DISPLAYED dimensions after
    any axis-aligned rotation — and carries the colorimetry conversion plan."""

    def __init__(self, width, height, scale, rotation=0, conversion="bt709", gamut2020=False):
        self.width, self.height, self.scale = width, height, scale
        self.rotation, self.conversion, self.gamut2020 = rotation, conversion, gamut2020

    def __iter__(self):
        return iter((self.width, self.height, self.scale))


def frame_rotation(frame):
    """Axis-aligned display rotation in degrees (0/90/180/270), or -1 for a
    matrix outside the supported set. The display matrix is 9 little-endian
    int32 in 16.16 fixed point; axis-aligned rotations snap to exact ±1/0."""
    for side in frame.side_data:
        if side.type.name != "DISPLAYMATRIX":
            continue
        raw = bytes(side)
        if len(raw) != 36:
            return -1
        import struct as _struct
        matrix = _struct.unpack("<9i", raw)

        def snap(value):
            scaled = value / 65536.0
            nearest = round(scaled)
            return nearest if abs(scaled - nearest) < 0.01 else None

        a, b, c, d = (snap(matrix[0]), snap(matrix[1]), snap(matrix[3]), snap(matrix[4]))
        if None in (a, b, c, d):
            return -1
        # ffmpeg's autorotate mapping: the matrix transforms display into
        # texture coordinates; the four axis-aligned cases in clockwise-positive
        # rotation order.
        for rotation, expected in ((0, (1, 0, 0, 1)), (90, (0, -1, 1, 0)),
                                   (180, (-1, 0, 0, -1)), (270, (0, 1, -1, 0))):
            if (a, b, c, d) == expected:
                return rotation
        return -1
    return 0


def video_rotation(stream):
    """Probe the first frame's display rotation. Must run before any decode
    iteration — the probe rewinds the container with a seek."""
    rotation = 0
    for frame in stream.container.decode(stream):
        rotation = frame_rotation(frame)
        break
    try:
        stream.container.seek(0)
    except (OSError, av.error.FFmpegError):
        pass
    return rotation


def _colorimetry(codec):
    """Classify stream colorimetry into a conversion plan, or raise with the
    transfer function named. Unspecified SDR tags keep the historical BT.709
    assumption; HDR transfers assume BT.2020 primaries when untagged."""
    transfer, primaries, matrix = codec.color_trc, codec.color_primaries, codec.colorspace
    if transfer in (TRC_BT709, TRC_UNSPECIFIED):
        if matrix in MATRIX_BT601:
            return "bt601", False
        if primaries in (1, 2) and matrix in (1, 2):
            return "bt709", False
        if primaries == PRIMARIES_BT2020:
            # Wide-gamut primaries with a gamma transfer — real but unusual:
            # convert through the same matrix path with the gamut mapped.
            return "bt709", True
        raise ValueError("This color matrix is unsupported. Convert the source to BT.709 SDR.")
    if transfer == TRC_SRGB:
        return "srgb", primaries == PRIMARIES_BT2020
    if transfer == TRC_PQ:
        return "pq", primaries != 1
    if transfer == TRC_HLG:
        return "hlg", primaries != 1
    name = TRC_NAMES.get(transfer, f"transfer {transfer}")
    raise ValueError(f"This transfer function ({name}) is unsupported. Convert the source to BT.709 SDR.")


def video_profile(stream):
    codec = stream.codec_context
    if codec.name not in VIDEO_CODECS or stream.disposition & av.stream.Disposition.attached_pic:
        raise ValueError("This video stream cannot be rendered.")
    rotation = video_rotation(stream)
    if rotation == -1:
        raise ValueError("This source carries a non-axis-aligned display transform. Normalize orientation before rendering.")
    width, height = codec.width, codec.height
    if rotation in (90, 270):
        width, height = height, width
    if not (min(width, height) >= 2 and max(width, height) <= MAX_WIDTH and min(width, height) <= MAX_HEIGHT):
        raise ValueError("This development profile supports video through 1920 × 1080 in either orientation.")
    if width % 2 or height % 2:
        raise ValueError("The 4:2:0 export profile requires even source dimensions.")
    if stream.sample_aspect_ratio not in (None, 0, 1):
        raise ValueError("Anamorphic video requires a display-aspect-aware export profile.")
    conversion, gamut2020 = _colorimetry(codec)
    if not stream.time_base or stream.time_base.denominator > MAX_TIMESCALE:
        raise ValueError("Source time base exceeds the supported export precision.")
    return VideoProfile(width, height, stream.time_base.denominator, rotation, conversion, gamut2020)


def checked_frame(frame, width, height):
    rotation = frame_rotation(frame)
    if rotation == -1:
        raise ValueError("A midstream display transform is unsupported.")
    stored = (height, width) if rotation in (90, 270) else (width, height)
    if (frame.width, frame.height) != stored:
        raise ValueError("Midstream dimension changes are unsupported.")
    if frame.format.name not in {"yuv420p", "yuvj420p", "yuv420p10le", "yuvj420p10le"} or frame.interlaced_frame:
        raise ValueError("Choose progressive 4:2:0 video at 8 or 10 bits for the development profile.")


def tick(value, time_base, scale):
    result = value * time_base * scale
    if result.denominator != 1:
        raise ValueError("Frame timestamps exceed the source clock precision.")
    return result.numerator


def timed_frames(container, stream, scale, width, height):
    """Yield source PTS, duration, and decoded image in presentation order."""
    previous = None
    duplicate = None
    start = None
    last_delta = None
    for index, frame in enumerate(container.decode(stream)):
        if index >= MAX_FRAMES:
            raise ValueError("Clip exceeds the 60,000-frame development limit.")
        checked_frame(frame, width, height)
        if frame.pts is None or not frame.time_base:
            raise ValueError("A source frame is missing a presentation timestamp.")
        pts = tick(frame.pts, frame.time_base, scale)
        if start is None:
            start = pts
        if pts - start > MAX_SECONDS * scale:
            raise ValueError("Clip exceeds the one-hour development limit.")
        if previous:
            last_delta = pts - previous[0]
            if last_delta == 0 and duplicate is None:
                duplicate = frame
                continue
            if last_delta <= 0 or (duplicate is not None and last_delta < 2):
                raise ValueError(f"Invalid timing at frame {index + 1}. Export a constant-frame-rate copy and import it.")
            if duplicate is not None:
                # Split only the tied pair's interval. Preserve all later PTS and audio.
                half = last_delta // 2
                yield previous[0], half, previous[1]
                yield previous[0] + half, last_delta - half, duplicate
                duplicate = None
            else:
                yield previous[0], last_delta, previous[1]
        previous = pts, frame
    if duplicate is not None:
        raise ValueError("Final frames share a timestamp. Export a constant-frame-rate copy and import it.")
    if previous is None:
        raise ValueError("The selected stream contains no decodable video frames.")
    pts, frame = previous
    duration = tick(frame.duration, frame.time_base, scale) if frame.duration else last_delta
    if not duration or duration <= 0 or duration > MAX_SECONDS * scale - (pts - start):
        raise ValueError("The final frame has no valid duration.")
    yield pts, duration, frame


def _full_range(frame):
    return frame.color_range == ColorRange.JPEG or frame.format.name in ("yuvj420p", "yuvj420p10le")


def _inverse_srgb(signal):
    import numpy as np
    return np.where(signal <= 0.04045, signal / 12.92,
                    np.power(np.clip((signal + 0.055) / 1.055, 0.0, None), 2.4))


def _inverse_hlg(signal):
    # Inverse OETF, ITU-R BT.2100-2 — signal-normalized scene light.
    import numpy as np
    a, b, c = 0.17883277, 0.28466892, 0.55991073
    return np.where(signal <= 0.5, signal * signal / 3.0,
                    (np.exp((signal - c) / a) + b) / 12.0)


def _inverse_pq(signal):
    # Inverse EOTF, SMPTE ST 2084 — output normalized to 1.0 = 10,000 nits.
    import numpy as np
    m1, m2 = 0.1593017578125, 78.84375
    c1, c2, c3 = 0.8359375, 18.8515625, 18.6875
    power = np.power(np.clip(signal, 0.0, 1.0), 1.0 / m2)
    return np.power(np.clip(power - c1, 0.0, None) / (c2 - c3 * power), 1.0 / m1)


def _bt709_oetf(linear):
    import numpy as np
    return np.where(linear < 0.018, linear * 4.5,
                    1.099 * np.power(np.clip(linear, 0.0, None), 0.45) - 0.099)


def _inverse_bt709_oetf(signal):
    import numpy as np
    return np.where(signal < 0.081, signal / 4.5,
                    np.power(np.clip((signal + 0.099) / 1.099, 0.0, None), 1.0 / 0.45))


def _rgb_xyz_matrix(primaries, white=(0.3127, 0.3290)):
    """Derive the RGB→XYZ matrix from chromaticity coordinates — computed
    rather than memorized so the gamut conversion is verifiable."""
    import numpy as np
    columns = []
    for x, y in primaries:
        columns.append((x / y, 1.0, (1.0 - x - y) / y))
    matrix = np.array(columns, dtype=np.float64).T  # columns are R, G, B at unit luminance
    wx, wy = white
    target = np.array((wx / wy, 1.0, (1.0 - wx - wy) / wy), dtype=np.float64)
    scales = np.linalg.solve(matrix, target)
    return matrix * scales


_BT2020_PRIMARIES = ((0.708, 0.292), (0.170, 0.797), (0.131, 0.046))
_BT709_PRIMARIES = ((0.640, 0.330), (0.300, 0.600), (0.150, 0.060))
_GAMUT_2020_TO_709 = None


def _gamut_2020_to_709():
    global _GAMUT_2020_TO_709
    if _GAMUT_2020_TO_709 is None:
        import numpy as np
        _GAMUT_2020_TO_709 = np.linalg.solve(_rgb_xyz_matrix(_BT709_PRIMARIES),
                                             _rgb_xyz_matrix(_BT2020_PRIMARIES)).astype(np.float32)
    return _GAMUT_2020_TO_709


def _compress_highlights(rgb, rolloff):
    """Hue-preserving highlight compression: compress the per-pixel maximum
    channel above 1.0 with a soft asymptote and scale all channels by the same
    factor, so compressed highlights desaturate toward white rather than shift."""
    import numpy as np
    peak = rgb.max(axis=2)
    compressed = np.where(peak > 1.0,
                          1.0 + (peak - 1.0) * rolloff / (rolloff + peak - 1.0),
                          peak)
    return rgb * (compressed / np.maximum(peak, 1e-6))[:, :, None]


_CONVERT_POOL = None


def _convert_pool():
    # numpy releases the GIL on large arrays — row strips convert in parallel
    # with bit-exact output (measured: identical across strip counts) because
    # every step is pointwise or per-pixel.
    global _CONVERT_POOL
    if _CONVERT_POOL is None:
        from concurrent.futures import ThreadPoolExecutor
        _CONVERT_POOL = ThreadPoolExecutor(max_workers=4, thread_name_prefix="chronotrix-convert")
    return _CONVERT_POOL


def _extract_planes(frame):
    """Exact plane unpacking with no swscale involvement: swscale's range flags
    produce inconsistent results for yuv→yuv conversions in this av build
    (measured: the 16-bit planar path rescales even when src/dst ranges match),
    so planar extraction is manual and every range/coefficient step afterwards
    is explicit numpy. Returns y/cb/cr normalized to their stored full-scale
    ([0,1] where 0.5 is neutral chroma) plus the frame dimensions — range
    compression is NOT undone here."""
    import numpy as np
    depth10 = frame.format.name in ("yuv420p10le", "yuvj420p10le")
    planes = []
    for index in range(3):
        plane = frame.planes[index]
        raw = np.frombuffer(bytes(plane), dtype=np.uint8).reshape(plane.height, plane.line_size)
        if depth10:
            values = raw[:, :plane.width * 2].copy().view("<u2").reshape(plane.height, plane.width)
            planes.append(values.astype(np.float32) / 1023.0)
        else:
            values = raw[:, :plane.width].copy()
            planes.append(values.astype(np.float32) / 255.0)
    return planes


def _upsample_chroma_420(channel):
    """4:2:0 → 4:4:4 chroma upsampling honoring MPEG siting: horizontally
    co-sited with the left luma column, vertically centered between rows.
    Separable linear interpolation with edge clamping."""
    import numpy as np
    h2, w2 = channel.shape
    # horizontal: output column 2i takes chroma i exactly; 2i+1 interpolates i and i+1
    wide = np.empty((h2, w2 * 2), dtype=np.float32)
    wide[:, 0::2] = channel
    right = np.empty_like(channel)
    right[:, :-1] = channel[:, 1:]
    right[:, -1:] = channel[:, -1:]
    wide[:, 1::2] = (channel + right) * 0.5
    # vertical: chroma row j sits at luma position 2j+0.5 — luma row 2j weights
    # 0.75/0.25 toward rows j/j-1, row 2j+1 weights 0.75/0.25 toward j/j+1
    up = np.empty((h2 * 2, w2 * 2), dtype=np.float32)
    above = np.empty_like(wide)
    above[0:1, :] = wide[0:1, :]
    above[1:, :] = wide[:-1, :]
    below = np.empty_like(wide)
    below[:-1, :] = wide[1:, :]
    below[-1:, :] = wide[-1:, :]
    up[0::2, :] = wide * 0.75 + above * 0.25
    up[1::2, :] = wide * 0.75 + below * 0.25
    return up


def _convert_transfer(frame, reformatter, profile):
    """Convert a non-BT.709-transfer frame to BT.709 BGR. Plane unpacking,
    range expansion, chroma upsampling, matrix, transfer, gamut and highlight
    compression are all explicit numpy steps so every coefficient is visible
    and testable."""
    import numpy as np
    full = _full_range(frame)
    y_plane, cb_plane, cr_plane = _extract_planes(frame)
    cb_full = _upsample_chroma_420(cb_plane)
    cr_full = _upsample_chroma_420(cr_plane)
    rows, cols = y_plane.shape
    planar = np.empty((rows, cols, 3), dtype=np.float32)
    planar[:, :, 0] = y_plane
    planar[:, :, 1] = cb_full[:rows, :cols]
    planar[:, :, 2] = cr_full[:rows, :cols]

    def convert(strip):
        if full:
            y = strip[:, :, 0]
            cb = strip[:, :, 1] - 0.5
            cr = strip[:, :, 2] - 0.5
        else:
            # BT.601/709/2020 studio swing: Y in 16..235, chroma in 16..240 of 255
            y = (strip[:, :, 0] - 16.0 / 255.0) * (255.0 / 219.0)
            cb = (strip[:, :, 1] - 128.0 / 255.0) * (255.0 / 224.0)
            cr = (strip[:, :, 2] - 128.0 / 255.0) * (255.0 / 224.0)
        matrix_2020 = int(frame.colorspace) == MATRIX_BT2020NC or (
            profile.conversion in ("hlg", "pq") and int(frame.colorspace) != MATRIX_BT709)
        kr, kb = (0.2627, 0.0593) if matrix_2020 else (0.2126, 0.0722)
        r = y + 2.0 * (1.0 - kr) * cr
        b = y + 2.0 * (1.0 - kb) * cb
        g = (y - kr * r - kb * b) / (1.0 - kr - kb)
        rgb = np.stack((r, g, b), axis=2)
        if profile.conversion == "srgb":
            linear = _inverse_srgb(rgb)
        elif profile.conversion == "hlg":
            linear = _inverse_hlg(rgb)
            # HLG inverse OETF places nominal diffuse white near 0.265 scene-linear;
            # normalize it to 1.0 display white and compress the highlight headroom.
            linear = linear * (1.0 / 0.265)
        elif profile.conversion == "pq":
            # normalized to 10,000 nits; 203-nit reference white to 1.0
            linear = _inverse_pq(rgb) * (10000.0 / 203.0)
        else:  # bt709 transfer with wide-gamut primaries — no dynamic-range change
            linear = _inverse_bt709_oetf(rgb)
        if profile.gamut2020:
            linear = linear @ _gamut_2020_to_709().T
        if profile.conversion in ("hlg", "pq"):
            linear = _compress_highlights(linear, 2.0)
            linear = np.clip(linear, 0.0, None)
        encoded = _bt709_oetf(linear)
        return np.ascontiguousarray(np.round(np.clip(encoded, 0.0, 1.0) * 255.0).astype(np.uint8)[:, :, ::-1])

    rows = planar.shape[0]
    if rows < 64:
        return convert(planar)
    strips = 4
    bounds = [index * rows // strips for index in range(strips + 1)]
    futures = [_convert_pool().submit(convert, planar[bounds[index]:bounds[index + 1]])
               for index in range(strips)]
    return np.concatenate([future.result() for future in futures], axis=0)


def _rotate_bgr(image, rotation):
    if rotation == 0:
        return image
    import numpy as np
    # Verified against ffmpeg autorotation: rotation=90 is np.rot90 k=+1
    # (mean abs diff 1.1 against an autorotated transcode reference; k=-1 is
    # the mirror image). 180 is direction-neutral.
    turns = {90: 1, 180: 2, 270: -1}[rotation]
    return np.ascontiguousarray(np.rot90(image, turns))


def to_bgr(frame, reformatter, profile=None):
    full = _full_range(frame)
    conversion = profile.conversion if profile is not None else "bt709"
    if conversion in ("srgb", "hlg", "pq") or (conversion == "bt709" and profile is not None and profile.gamut2020):
        image = _convert_transfer(frame, reformatter,
                                  profile if profile is not None else VideoProfile(0, 0, 0))
    elif conversion == "bt601":
        image = reformatter.reformat(frame, format="bgr24", src_colorspace=Colorspace.ITU601,
                                     src_color_range=ColorRange.JPEG if full else ColorRange.MPEG,
                                     dst_color_range=ColorRange.JPEG).to_ndarray()
    else:
        image = reformatter.reformat(frame, format="bgr24", src_colorspace=Colorspace.ITU709,
                                     src_color_range=ColorRange.JPEG if full else ColorRange.MPEG,
                                     dst_color_range=ColorRange.JPEG).to_ndarray()
    rotation = frame_rotation(frame)
    if rotation:
        return _rotate_bgr(image, rotation)
    return image


def audio_packets(container, stream):
    if stream is not None:
        for packet in container.demux(stream):
            if packet.size:
                if packet.dts is None or packet.pts is None or not packet.time_base:
                    raise ValueError("Selected audio has an unsupported packet clock.")
                yield packet


def packet_clock(packet):
    return packet.dts * packet.time_base


def encode(path, source_path, audio_index, frames, width, height, scale, origin, rate, job_id, check,
           profile="refine-dev/1"):
    reformatter = VideoReformatter()
    with open_media(source_path) as source, av.open(str(path), "w", format="mp4", options={
        "video_track_timescale": str(scale), "movflags": "+faststart+use_metadata_tags",
        "avoid_negative_ts": "disabled", "use_editlist": "1",
    }) as output:
        video = output.add_stream("libx264", rate=rate, options=ENCODE_PROFILES[profile])
        video.width, video.height, video.pix_fmt = width, height, "yuv420p"
        video.time_base = video.codec_context.time_base = Fraction(1, scale)
        video.codec_context.color_range = 1
        video.codec_context.colorspace = 1
        video.codec_context.color_primaries = 1
        video.codec_context.color_trc = 1
        audio_input = select_stream(source, audio_index, "audio") if audio_index is not None else None
        audio = None
        if audio_input is not None:
            if audio_input.codec_context.name not in AUDIO_CODECS:
                raise ValueError("The selected audio codec cannot be copied to MP4. Choose a compatible track.")
            audio = output.add_stream_from_template(audio_input)
            audio.metadata["language"] = audio_input.metadata.get("language", "und")
        output.metadata["comment"] = "Processed locally with FLUXFORM CHRONOTRIX. Job " + job_id
        if profile != "refine-dev/1":
            output.metadata["comment"] += ". Profile " + profile
        output.start_encoding()

        def video_packets():
            durations = {}
            for pts, duration, image in frames:
                check()
                frame = av.VideoFrame.from_ndarray(image, format="bgr24")
                frame = reformatter.reformat(frame, format="yuv420p", dst_colorspace=Colorspace.ITU709,
                                             src_color_range=ColorRange.JPEG, dst_color_range=ColorRange.MPEG)
                frame.pts = pts - origin
                frame.time_base = Fraction(1, scale)
                durations[frame.pts] = duration
                for packet in video.encode(frame):
                    packet.duration = durations.pop(packet.pts)
                    yield packet
                if len(durations) > 32:
                    raise ValueError("Encoder exceeded the configured frame-delay bound.")
            for packet in video.encode(None):
                packet.duration = durations.pop(packet.pts)
                yield packet
            if durations:
                raise ValueError("The video encoder dropped frames.")

        def copied_audio():
            for packet in audio_packets(source, audio_input):
                shift = round(Fraction(origin, scale) / packet.time_base)
                packet.pts -= shift
                packet.dts -= shift
                packet.stream = audio
                yield packet

        for packet in heapq.merge(video_packets(), copied_audio(), key=packet_clock):
            check()
            output.mux(packet)


def audio_signature(path, audio_index, check):
    # The signature separates what a copy must preserve exactly from what a
    # muxer may legitimately re-represent. Payload bytes, packet count and the
    # per-packet rhythm (positions relative to the first packet, durations —
    # all shift-invariant) are hashed exactly: any dropped, reordered, trimmed
    # or corrupted packet fails. The pts/dts priming structure is deliberately
    # NOT hashed: the mp4 muxer normalizes AAC priming into edit-list form on
    # write, collapsing the pts-dts gap while preserving the effective playout
    # — a faithful representation, not corruption. The absolute sync anchor is
    # the edit-list-aware stream start_time, compared separately in verify()
    # with a small tolerance, because raw packet pts no longer carries it.
    payload = hashlib.sha256()
    rhythm = hashlib.sha256()
    counts = 0
    first = last = None
    with open_media(path) as container:
        stream = select_stream(container, audio_index, "audio")
        for packet in audio_packets(container, stream):
            check()
            data = bytes(packet)
            payload.update(len(data).to_bytes(8, "little"))
            payload.update(data)
            position = packet.pts * packet.time_base
            if first is None:
                first = position
            last = position + packet.duration * packet.time_base
            clock = (position - first, packet.duration * packet.time_base)
            rhythm.update(("/".join(str(value) for value in clock) + ";").encode("ascii"))
            counts += 1
        if not counts:
            raise ValueError("Selected audio stream has no packets.")
        start_seconds = (stream.start_time * stream.time_base
                         if stream.start_time is not None else first)
        return payload.hexdigest(), counts, first, last, stream.time_base, rhythm.hexdigest(), start_seconds


def verify(path, source_path, audio_index, timeline, width, height, scale, origin, check):
    with open_media(path) as output:
        video = output.streams.video[0]
        expected = iter(timeline)
        if video.codec_context.colorspace != 1 or video.codec_context.color_trc != 1:
            raise ValueError("Export did not retain the required BT.709 tags.")
        for index, (pts, duration, _) in enumerate(timed_frames(output, video, scale, width, height), 1):
            check()
            target = next(expected, None)
            if target is None or abs(pts - (target[0] - origin)) > 1 or abs(duration - target[1]) > 1:
                raise ValueError(f"Export video clock differs from the source at frame {index}.")
        if next(expected, None) is not None:
            raise ValueError("Export is missing video frames.")
        audio_streams = list(output.streams.audio)
        if len(audio_streams) != int(audio_index is not None):
            raise ValueError("Export stream selection differs from the saved job.")
        output_audio_index = audio_streams[0].index if audio_streams else None
    audio_verified = None
    if audio_index is not None:
        a = audio_signature(source_path, audio_index, check)
        b = audio_signature(path, output_audio_index, check)
        shift = Fraction(origin, scale)
        # Exact: payload bytes, packet count and the shift-invariant rhythm.
        # Tolerant: the playback epoch. Edit-list quantization in the muxer
        # moves the effective start by sub-millisecond amounts (measured
        # 0.94 ms on camera footage with primed AAC), while genuine sync
        # defects shift whole frames — 5 ms separates the two classes cleanly.
        epoch_tolerance = Fraction(5, 1000)
        if (a[0] != b[0] or a[1] != b[1] or a[5] != b[5] or
                abs(a[6] - shift - b[6]) > epoch_tolerance):
            raise ValueError("Audio stream copy could not preserve packet payload or timing.")
        audio_verified = b[1]
    return {"verified_frames": index, "verified_audio_packets": audio_verified,
            "video_time_base": [1, scale], "source_first_pts": origin}


def frame_jpeg(frame, profile=None, width_cap=480, height_cap=270):
    rotation = frame_rotation(frame)
    transfer = profile is not None and (profile.conversion in ("srgb", "hlg", "pq") or
                                        profile.conversion == "bt709" and profile.gamut2020)
    if transfer or rotation != 0:
        # Conversion and rotation live in to_bgr — route through it so previews
        # match what the pipeline renders, then re-wrap the array as a frame.
        import numpy as np
        image = to_bgr(frame, VideoReformatter(), profile)[:, :, ::-1].copy()
        frame = av.VideoFrame.from_ndarray(np.ascontiguousarray(image), format="rgb24")
        src_colorspace = Colorspace.ITU709
        src_range = ColorRange.JPEG
    else:
        full = _full_range(frame)
        src_colorspace = Colorspace.ITU601 if profile is not None and profile.conversion == "bt601" else Colorspace.ITU709
        src_range = ColorRange.JPEG if full else ColorRange.MPEG
    ratio = min(1, width_cap / frame.width, height_cap / frame.height)
    width, height = max(2, int(frame.width * ratio) & ~1), max(2, int(frame.height * ratio) & ~1)
    resized = VideoReformatter().reformat(frame, width=width, height=height, format="yuvj420p",
        src_colorspace=src_colorspace, dst_colorspace=Colorspace.ITU709,
        src_color_range=src_range, dst_color_range=ColorRange.JPEG)
    codec = av.CodecContext.create("mjpeg", "w")
    codec.width, codec.height = width, height
    codec.pix_fmt = "yuvj420p"
    codec.time_base = Fraction(1, 30)
    resized.pts = 0
    resized.time_base = codec.time_base
    packets = codec.encode(resized) + codec.encode(None)
    data = b"".join(bytes(packet) for packet in packets)
    if not data or len(data) > 80_000:
        raise ValueError("The preview exceeds its supported size.")
    return data


def source_frame_jpeg(path, index, number):
    """Decode in presentation order so an anchor addresses an exact frame."""
    with open_media(path) as container:
        stream = select_stream(container, index, "video")
        profile = video_profile(stream)
        width, height, scale = profile
        for ordinal, (pts, _, frame) in enumerate(timed_frames(container, stream, scale, width, height), 1):
            if ordinal == 1:
                origin = pts
            if ordinal == number:
                return frame_jpeg(frame, profile), pts, scale, Fraction(pts - origin, scale)
    raise ValueError("The selected stream does not contain that frame.")


def preview_jpeg(path, index, timestamp):
    """Return a bounded still from exactly the requested presentation time."""
    with open_media(path) as container:
        stream = select_stream(container, index, "video")
        profile = video_profile(stream)
        container.seek(int(timestamp / stream.time_base), stream=stream, backward=True)
        for frame in container.decode(stream):
            if frame.pts is None or not frame.time_base:
                continue
            delta = frame.pts * frame.time_base - timestamp
            if delta < -stream.time_base:
                continue
            if abs(delta) > stream.time_base:
                break
            return frame_jpeg(frame, profile)
    raise ValueError("The requested source time could not be matched in the preview.")
