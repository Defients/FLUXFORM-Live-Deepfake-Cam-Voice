#!/usr/bin/env python3
"""
Copyright (c) 2022, Sensity B.V. All rights reserved.
licensed under the BSD 3-Clause "New" or "Revised" License.
"""

import traceback
import os
import sys
from pathlib import Path
from typing import Union

import click
import yaml

from .ocular_settings import load_profile
from .dot import DOT
from .config import load_settings, PRESETS


def run(
    swap_type: str,
    source: str,
    target: Union[int, str],
    model_path: str = None,
    parsing_model_path: str = None,
    arcface_model_path: str = None,
    checkpoints_dir: str = None,
    gpen_type: str = None,
    gpen_path: str = "saved_models/gpen",
    crop_size: int = 224,
    head_pose: bool = False,
    save_folder: str = None,
    show_fps: bool = False,
    use_gpu: bool = False,
    use_video: bool = False,
    use_image: bool = False,
    limit: int = None,
    preset: str = None,
    gpen_route: str = None,
    gpen_strength: float = None,
    detector_cadence: int = None,
    fp16: bool = False,
    jaw_narrow: float = None,
    neck_thin: float = None,
    chin_lift: float = None,
    face_compress: float = None,
    face_scale: float = None,
    crease_smooth: float = None,
    midline_align: float = None,
    philtrum_shorten: float = None,
    philtrum_soften: float = None,
    philtrum_flatten: float = None,
    philtrum_width: float = None,
    philtrum_shadow_reduce: float = None,
    philtrum_debug: bool = None,
    lip_width: float = None,
    lip_upper_fullness: float = None,
    lip_lower_fullness: float = None,
    lip_cupid_definition: float = None,
    lip_corner_lift: float = None,
    lip_edge_soften: float = None,
    lip_debug: bool = None,
    **extra,
):
    """Builds a DOT object and runs it.

    Args:
        swap_type (str): The type of swap to run.
        source (str): The source image or video.
        target (Union[int, str]): The target image or video.
        model_path (str, optional): The path to the model's weights. Defaults to None.
        parsing_model_path (str, optional): The path to the parsing model. Defaults to None.
        arcface_model_path (str, optional): The path to the arcface model. Defaults to None.
        checkpoints_dir (str, optional): The path to the checkpoints directory. Defaults to None.
        gpen_type (str, optional): The type of gpen model to use. Defaults to None.
        gpen_path (str, optional): The path to the gpen models. Defaults to "saved_models/gpen".
        crop_size (int, optional): The size to crop the images to. Defaults to 224.
        save_folder (str, optional): The path to the save folder. Defaults to None.
        show_fps (bool, optional): Pass flag to show fps value. Defaults to False.
        use_gpu (bool, optional): Pass flag to use GPU else use CPU. Defaults to False.
        use_video (bool, optional): Pass flag to use video-swap pipeline. Defaults to False.
        use_image (bool, optional): Pass flag to use image-swap pipeline. Defaults to False.
        limit (int, optional): The number of frames to process. Defaults to None.
    """
    try:
        # initialize dot
        _dot = DOT(use_video=use_video, use_image=use_image, save_folder=save_folder)

        # build dot
        option = _dot.build_option(
            swap_type=swap_type,
            use_gpu=use_gpu,
            gpen_type=gpen_type,
            gpen_path=gpen_path,
            crop_size=crop_size,
        )

        # apply typed pipeline settings (additive; preserves legacy behavior
        # when no preset/overrides are given). Only SimswapOption carries the
        # new crop-native GPEN / stabilization / disclosure attributes.
        settings = load_settings(preset=preset, crop_size=crop_size,
                                 gpen_type=gpen_type, gpen_route=gpen_route,
                                 gpen_strength=gpen_strength,
                                 detector_cadence=detector_cadence,
                                 fp16=fp16, jaw_narrow=jaw_narrow,
                                 neck_thin=neck_thin, chin_lift=chin_lift,
                                 face_compress=face_compress,
                                 face_scale=face_scale,
                                 crease_smooth=crease_smooth,
                                 midline_align=midline_align,
                                 philtrum_shorten=philtrum_shorten,
                                 philtrum_soften=philtrum_soften,
                                 philtrum_flatten=philtrum_flatten,
                                 philtrum_width=philtrum_width,
                                 philtrum_shadow_reduce=philtrum_shadow_reduce,
                                 philtrum_debug=philtrum_debug,
                                 lip_width=lip_width,
                                 lip_upper_fullness=lip_upper_fullness,
                                 lip_lower_fullness=lip_lower_fullness,
                                 lip_cupid_definition=lip_cupid_definition,
                                 lip_corner_lift=lip_corner_lift,
                                 lip_edge_soften=lip_edge_soften,
                                 lip_debug=lip_debug,
                                 ocular=extra.get("ocular"),
                                 **{k: v for k, v in extra.items()
                                    if (k.startswith("derma_") or k.startswith("trachea_")
                                        or k.startswith("limb_") or k.startswith("voidplate_"))
                                    and v is not None})
        for k, v in settings.asdict().items():
            if hasattr(option, k):
                setattr(option, k, v)

        if swap_type == "simswap":
            option.ocular_source = extra.get("ocular_source") or "./configs/simswap.yaml"
            option.fluxscope_mode = extra.get("fluxscope_mode")

        if extra.get("camtrix_settings") is not None:
            option.camtrix_settings = extra["camtrix_settings"]

        # run dot
        _dot.generate(
            option=option,
            source=source,
            target=target,
            show_fps=show_fps,
            model_path=model_path,
            limit=limit,
            parsing_model_path=parsing_model_path,
            arcface_model_path=arcface_model_path,
            checkpoints_dir=checkpoints_dir,
            opt_crop_size=crop_size,
            head_pose=head_pose,
            **({"opt_fp16": settings.fp16} if swap_type == "simswap" else {}),
        )
    except:  # noqa
        if extra.get("camtrix_settings") is not None or os.environ.get("DOT_CAMTRIX_LIVE_TRIAL"):
            raise
        print(traceback.format_exc())


@click.command()
@click.option(
    "--swap_type",
    "swap_type",
    type=click.Choice(["fomm", "faceswap_cv2", "simswap"], case_sensitive=False),
)
@click.option(
    "--source",
    "source",
    required=False,
    default=None,
    help="Images to swap with target",
)
@click.option(
    "--target",
    "target",
    required=False,
    default=None,
    help="Cam ID or target media",
)
@click.option(
    "--model_path",
    "model_path",
    default=None,
    help="Path to 68-point facial landmark detector for FaceSwap-cv2 or to the model's weights for the FOM",
)
@click.option(
    "--parsing_model_path",
    "parsing_model_path",
    default=None,
    help="Path to the parsing model",
)
@click.option(
    "--arcface_model_path",
    "arcface_model_path",
    default=None,
    help="Path to arcface model",
)
@click.option(
    "--checkpoints_dir",
    "checkpoints_dir",
    default=None,
    help="models are saved here",
)
@click.option(
    "--gpen_type",
    "gpen_type",
    default=None,
    type=click.Choice(["gpen_256", "gpen_512"]),
)
@click.option(
    "--gpen_path",
    "gpen_path",
    default="saved_models/gpen",
    help="Path to gpen models.",
)
@click.option("--crop_size", "crop_size", type=int, default=224)
@click.option("--save_folder", "save_folder", type=str, default=None)
@click.option(
    "--show_fps",
    "show_fps",
    type=bool,
    default=False,
    is_flag=True,
    help="Pass flag to show fps value.",
)
@click.option(
    "--use_gpu",
    "use_gpu",
    type=bool,
    default=False,
    is_flag=True,
    help="Pass flag to use GPU else use CPU.",
)
@click.option(
    "--use_video",
    "use_video",
    type=bool,
    default=False,
    is_flag=True,
    help="Pass flag to use video-swap pipeline.",
)
@click.option(
    "--use_image",
    "use_image",
    type=bool,
    default=False,
    is_flag=True,
    help="Pass flag to use image-swap pipeline.",
)
@click.option("--limit", "limit", type=int, default=None)
@click.option(
    "--preset",
    "preset",
    type=click.Choice(list(PRESETS.keys()), case_sensitive=False),
    default=None,
    help="Processing preset: natural_live, quality_live, low_light, fast_live.",
)
@click.option(
    "--gpen_route",
    "gpen_route",
    type=click.Choice(["crop_native", "full_frame"], case_sensitive=False),
    default=None,
    help="GPEN route. crop_native (default, fast) reuses SimSwap geometry; "
    "full_frame is the legacy double-detect path.",
)
@click.option("--gpen_strength", "gpen_strength", type=float, default=None,
              help="GPEN restoration blend 0..1 (lower = less waxy).")
@click.option("--detector_cadence", "detector_cadence", type=int, default=None,
              help="Full face detection every N frames (1 = every frame).")
@click.option("--fp16", "fp16", type=bool, default=False, is_flag=True,
              help="Enable fp16 autocast (evaluated slower on 224/256; off by default).")
@click.option("--jaw_narrow", "jaw_narrow", type=float, default=None,
              help="Geometric jaw narrowing fraction (0=off, 0.10=10% narrower).")
@click.option("--neck_thin", "neck_thin", type=float, default=None,
              help="Geometric neck thinning fraction (0=off, 0.15=15% thinner).")
@click.option("--chin_lift", "chin_lift", type=float, default=None,
              help="Geometric chin lift fraction (0=off, 0.04=4%). Keep subtle.")
@click.option("--face_compress", "face_compress", type=float, default=None,
              help="Vertical face compression fraction (0=off, 0.06=6%).")
@click.option("--face_scale", "face_scale", type=float, default=None,
              help="Uniform face shrink toward centre (0=off, 0.05=5% smaller)."
              " Smaller face on same head reads younger.")
@click.option("--crease_smooth", "crease_smooth", type=float, default=None,
              help="Perioral crease smoothing 0..1 (0=off, 0.65=default)."
              " Removes philtrum/nasolabial/lip-side crease troughs.")
@click.option("--midline_align", "midline_align", type=float, default=None,
              help="Slide the philtrum and mouth under the nose on a frontal "
              "face (0=off, 1=full, default 1). Does not move the nose "
              "bridge. Off when the head is turned.")
@click.option("--philtrum_shorten", "philtrum_shorten", type=float, default=None,
              help="PHILTRIX: shorten the philtrum by this fraction of its height (0..0.20).")
@click.option("--philtrum_soften", "philtrum_soften", type=float, default=None,
              help="PHILTRIX: reduce philtrum ridge contrast (0..0.50).")
@click.option("--philtrum_flatten", "philtrum_flatten", type=float, default=None,
              help="PHILTRIX: lift the central philtrum groove (0..0.40).")
@click.option("--philtrum_width", "philtrum_width", type=float, default=None,
              help="PHILTRIX: signed philtrum width (-0.15..0.15).")
@click.option("--philtrum_shadow_reduce", "philtrum_shadow_reduce", type=float, default=None,
              help="PHILTRIX: lift shadow under the nose (0..0.50).")
@click.option("--philtrum_debug", "philtrum_debug", is_flag=True, default=False,
              help="Show the PHILTRIX preview inset on the camera window.")
@click.option("--lip_width", "lip_width", type=float, default=None,
              help="LIPTRIX: signed mouth width (-0.15..0.15).")
@click.option("--lip_upper_fullness", "lip_upper_fullness", type=float, default=None,
              help="LIPTRIX: signed upper-lip thickness (-0.25..0.25).")
@click.option("--lip_lower_fullness", "lip_lower_fullness", type=float, default=None,
              help="LIPTRIX: signed lower-lip thickness (-0.25..0.25).")
@click.option("--lip_cupid_definition", "lip_cupid_definition", type=float, default=None,
              help="LIPTRIX: signed Cupid's bow definition (-0.15..0.15).")
@click.option("--lip_corner_lift", "lip_corner_lift", type=float, default=None,
              help="LIPTRIX: signed mouth-corner lift (-0.08..0.08).")
@click.option("--lip_edge_soften", "lip_edge_soften", type=float, default=None,
              help="LIPTRIX: vermilion-edge contrast reduction (0..0.30).")
@click.option("--lip_debug", "lip_debug", is_flag=True, default=False,
              help="Show the LIPTRIX preview inset on the camera window.")
@click.option("--diagnose", "diagnose", is_flag=True, default=False,
              help="Run environment + weight + smoke-test diagnostics and exit.")
@click.option("--fluxscope", type=click.Choice(["off", "sampled", "detailed"]),
              envvar="DOT_FLUXSCOPE", help="Live SimSwap frame counters and stage timing.")
@click.option("--camtrix-profile", type=click.Path(exists=True, dir_okay=False),
              help="Use the selected CAMTRIX live-camera profile.")
@click.option("--benchmark", "benchmark", is_flag=True, default=False,
              help="Run the offline benchmark on a target clip/image and exit.")
@click.option("--benchmark_frames", "benchmark_frames", type=int, default=300)
@click.option(
    "-c",
    "--config",
    "config_file",
    help="Configuration file. Overrides duplicate options passed.",
    required=False,
    default=None,
)
def main(
    swap_type: str,
    source: str,
    target: Union[int, str],
    model_path: str = None,
    parsing_model_path: str = None,
    arcface_model_path: str = None,
    checkpoints_dir: str = None,
    gpen_type: str = None,
    gpen_path: str = "saved_models/gpen",
    crop_size: int = 224,
    save_folder: str = None,
    show_fps: bool = False,
    use_gpu: bool = False,
    use_video: bool = False,
    use_image: bool = False,
    limit: int = None,
    preset: str = None,
    gpen_route: str = None,
    gpen_strength: float = None,
    detector_cadence: int = None,
    fp16: bool = False,
    jaw_narrow: float = None,
    neck_thin: float = None,
    chin_lift: float = None,
    face_compress: float = None,
    face_scale: float = None,
    crease_smooth: float = None,
    midline_align: float = None,
    philtrum_shorten: float = None,
    philtrum_soften: float = None,
    philtrum_flatten: float = None,
    philtrum_width: float = None,
    philtrum_shadow_reduce: float = None,
    philtrum_debug: bool = False,
    lip_width: float = None,
    lip_upper_fullness: float = None,
    lip_lower_fullness: float = None,
    lip_cupid_definition: float = None,
    lip_corner_lift: float = None,
    lip_edge_soften: float = None,
    lip_debug: bool = False,
    diagnose: bool = False,
    benchmark: bool = False,
    benchmark_frames: int = 300,
    fluxscope: str = None,
    camtrix_profile: str = None,
    config_file: str = None,
):
    """CLI entrypoint for dot."""
    # load config, if provided
    config = {}
    if config_file is not None:
        config_path = Path(config_file).resolve()
        config = yaml.safe_load(config_path.read_text(encoding="utf-8-sig")) or {}
        click.echo(f"[DOT] profile: {config_path}")
    if detector_cadence is None:
        detector_cadence = config.get("detector_cadence")

    camera_settings = None
    if camtrix_profile:
        if use_video or use_image or benchmark or diagnose or target is not None:
            raise click.UsageError("Select a CAMTRIX profile only for live camera input and omit --target.")
        from .camtrix.config import load
        try:
            camera_settings = load(camtrix_profile)
        except (ValueError, TypeError, OSError, yaml.YAMLError) as exc:
            raise click.UsageError("Invalid CAMTRIX profile: %s" % exc) from exc
        target = "0"  # DOT's legacy camera argument; the profile selects the source.

    # --diagnose: report env + weights + smoke test, then exit
    if diagnose:
        from .diagnose import diagnose as _diag
        cfg_path = config_file or "./configs/simswap.yaml"
        sys.exit(_diag(cfg_path, gpen_path, crop_size))

    # --benchmark: run offline benchmark on the target clip/image, then exit
    if benchmark:
        from pathlib import Path as _P
        import subprocess as _sp
        py = _P(sys.executable)
        script = _P(__file__).resolve().parents[2] / "scripts" / "fluxbench.py"
        label = preset or "benchmark"
        cmd = [str(py), str(script), "--config", config_file or "./configs/simswap.yaml",
               "--preset", preset or "natural_live", "--frames", str(benchmark_frames),
               "--out", f"reports/{label}.json"]
        for flag, value in (("--source", source), ("--target", target),
                            ("--gpen-strength", gpen_strength), ("--gpen-type", gpen_type),
                            ("--gpen-route", gpen_route), ("--gpen-path", gpen_path),
                            ("--crop-size", crop_size)):
            if value is not None:
                cmd.extend((flag, str(value)))
        if fluxscope in ("sampled", "detailed"):
            cmd.extend(("--mode", fluxscope))
        if fp16:
            cmd.append("--fp16")
        rc = _sp.call(cmd)
        sys.exit(rc)

    # run dot
    run(
        swap_type=config.get("swap_type", swap_type),
        fluxscope_mode=fluxscope,
        camtrix_settings=camera_settings,
        ocular=load_profile(config, config_file or "./configs/simswap.yaml"),
        ocular_source=config_file,
        source=source,
        target=target,
        model_path=config.get("model_path", model_path),
        parsing_model_path=config.get("parsing_model_path", parsing_model_path),
        arcface_model_path=config.get("arcface_model_path", arcface_model_path),
        checkpoints_dir=config.get("checkpoints_dir", checkpoints_dir),
        gpen_type=config.get("gpen_type", gpen_type),
        gpen_path=config.get("gpen_path", gpen_path),
        crop_size=config.get("crop_size", crop_size),
        head_pose=config.get("head_pose", False),
        save_folder=save_folder,
        show_fps=show_fps,
        use_gpu=use_gpu,
        use_video=use_video,
        use_image=use_image,
        limit=limit,
        preset=preset,
        gpen_route=gpen_route,
        gpen_strength=gpen_strength,
        detector_cadence=detector_cadence,
        fp16=fp16,
        jaw_narrow=config.get("jaw_narrow", jaw_narrow),
        neck_thin=config.get("neck_thin", neck_thin),
        chin_lift=config.get("chin_lift", chin_lift),
        face_compress=config.get("face_compress", face_compress),
        face_scale=config.get("face_scale", face_scale),
        crease_smooth=config.get("crease_smooth", crease_smooth),
        midline_align=config.get("midline_align", midline_align),
        philtrum_shorten=config.get("philtrum_shorten", philtrum_shorten),
        philtrum_soften=config.get("philtrum_soften", philtrum_soften),
        philtrum_flatten=config.get("philtrum_flatten", philtrum_flatten),
        philtrum_width=config.get("philtrum_width", philtrum_width),
        philtrum_shadow_reduce=config.get("philtrum_shadow_reduce", philtrum_shadow_reduce),
        philtrum_debug=config.get("philtrum_debug", philtrum_debug),
        lip_width=config.get("lip_width", lip_width),
        lip_upper_fullness=config.get("lip_upper_fullness", lip_upper_fullness),
        lip_lower_fullness=config.get("lip_lower_fullness", lip_lower_fullness),
        lip_cupid_definition=config.get("lip_cupid_definition", lip_cupid_definition),
        lip_corner_lift=config.get("lip_corner_lift", lip_corner_lift),
        lip_edge_soften=config.get("lip_edge_soften", lip_edge_soften),
        lip_debug=config.get("lip_debug", lip_debug),
        **{
            k: v for k, v in config.items()
            if str(k).startswith("derma_") or str(k).startswith("trachea_")
            or str(k).startswith("limb_") or str(k).startswith("voidplate_")
        },
    )


if __name__ == "__main__":
    main()
