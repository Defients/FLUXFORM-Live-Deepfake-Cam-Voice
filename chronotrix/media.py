"""Local container admission, source-clock frames and verified MP4 export."""

import hashlib
import heapq
from fractions import Fraction
from pathlib import Path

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


def probe(path):
    with open_media(path) as source:
        streams = []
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
                        video_profile(stream)
                    except ValueError as error:
                        row["unsupported"] = str(error)
            else:
                row.update(sample_rate=context.sample_rate, channels=context.channels,
                           default=bool(stream.disposition & av.stream.Disposition.default),
                           copy_supported=context.name in AUDIO_CODECS)
            streams.append(row)
        return {"streams": streams, "duration_seconds": source.duration / av.time_base
                if source.duration is not None else None}


def select_stream(container, index, kind):
    if not 0 <= index < len(container.streams):
        raise ValueError(f"Selected {kind} stream is unavailable.")
    stream = container.streams[index]
    if stream.type != kind:
        raise ValueError(f"Selected stream is not {kind}.")
    return stream


def video_profile(stream):
    codec = stream.codec_context
    if codec.name not in VIDEO_CODECS or stream.disposition & av.stream.Disposition.attached_pic:
        raise ValueError("This video stream cannot be rendered.")
    if not (2 <= codec.width <= MAX_WIDTH and 2 <= codec.height <= MAX_HEIGHT):
        raise ValueError("This development profile supports landscape video through 1920 × 1080.")
    if codec.width % 2 or codec.height % 2:
        raise ValueError("The 4:2:0 export profile requires even source dimensions.")
    if stream.sample_aspect_ratio not in (None, 0, 1):
        raise ValueError("Anamorphic video requires a display-aspect-aware export profile.")
    if codec.colorspace not in (1, 2) or codec.color_primaries not in (1, 2) or codec.color_trc not in (1, 2):
        raise ValueError("This profile supports BT.709 SDR. Choose an explicitly converted source.")
    if not stream.time_base or stream.time_base.denominator > MAX_TIMESCALE:
        raise ValueError("Source time base exceeds the supported export precision.")
    return codec.width, codec.height, stream.time_base.denominator


def checked_frame(frame, width, height):
    if (frame.width, frame.height) != (width, height):
        raise ValueError("Midstream dimension changes are unsupported.")
    if frame.format.name not in {"yuv420p", "yuvj420p"} or frame.interlaced_frame:
        raise ValueError("Choose progressive 8-bit 4:2:0 SDR video for the development profile.")
    if any(side.type.name == "DISPLAYMATRIX" for side in frame.side_data):
        raise ValueError("This source carries a display transform. Normalize orientation before rendering.")
    if frame.colorspace not in (1, 2):
        raise ValueError("This profile supports BT.709 SDR. Choose an explicitly converted source.")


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


def to_bgr(frame, reformatter):
    full = frame.color_range == ColorRange.JPEG or frame.format.name == "yuvj420p"
    return reformatter.reformat(frame, format="bgr24", src_colorspace=Colorspace.ITU709,
                                src_color_range=ColorRange.JPEG if full else ColorRange.MPEG,
                                dst_color_range=ColorRange.JPEG).to_ndarray()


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
    payload = hashlib.sha256()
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
            clock = (position - first, packet.dts * packet.time_base - first,
                     packet.duration * packet.time_base)
            payload.update(("/".join(str(value) for value in clock) + ";").encode("ascii"))
            counts += 1
        if not counts:
            raise ValueError("Selected audio stream has no packets.")
        return payload.hexdigest(), counts, first, last, stream.time_base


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
        tolerance = max(a[4], b[4])
        if a[:2] != b[:2] or any(abs(a[i] - shift - b[i]) > tolerance for i in (2, 3)):
            raise ValueError("Audio stream copy could not preserve packet payload or timing.")
        audio_verified = b[1]
    return {"verified_frames": index, "verified_audio_packets": audio_verified,
            "video_time_base": [1, scale], "source_first_pts": origin}


def frame_jpeg(frame):
    ratio = min(1, 480 / frame.width, 270 / frame.height)
    width, height = max(2, int(frame.width * ratio) & ~1), max(2, int(frame.height * ratio) & ~1)
    full = frame.color_range == ColorRange.JPEG or frame.format.name == "yuvj420p"
    resized = VideoReformatter().reformat(frame, width=width, height=height, format="yuvj420p",
        src_colorspace=Colorspace.ITU709, dst_colorspace=Colorspace.ITU709,
        src_color_range=ColorRange.JPEG if full else ColorRange.MPEG, dst_color_range=ColorRange.JPEG)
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
        width, height, scale = video_profile(stream)
        for ordinal, (pts, _, frame) in enumerate(timed_frames(container, stream, scale, width, height), 1):
            if ordinal == 1:
                origin = pts
            if ordinal == number:
                return frame_jpeg(frame), pts, scale, Fraction(pts - origin, scale)
    raise ValueError("The selected stream does not contain that frame.")


def preview_jpeg(path, index, timestamp):
    """Return a bounded still from exactly the requested presentation time."""
    with open_media(path) as container:
        stream = select_stream(container, index, "video")
        container.seek(int(timestamp / stream.time_base), stream=stream, backward=True)
        for frame in container.decode(stream):
            if frame.pts is None or not frame.time_base:
                continue
            delta = frame.pts * frame.time_base - timestamp
            if delta < -stream.time_base:
                continue
            if abs(delta) > stream.time_base:
                break
            return frame_jpeg(frame)
    raise ValueError("The requested source time could not be matched in the preview.")
