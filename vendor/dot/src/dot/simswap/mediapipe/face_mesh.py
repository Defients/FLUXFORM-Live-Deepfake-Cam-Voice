#!/usr/bin/env python3

from typing import List, Optional, Tuple

import cv2
import mediapipe as mp
import numpy as np
from mediapipe.framework.formats.landmark_pb2 import NormalizedLandmark

from .utils import face_align_ffhqandnewarc as face_align
from .utils import mediapipe_landmarks

mp_face_mesh = mp.solutions.face_mesh


class FaceMesh:
    """Wrapper class of Mediapipe's FaceMesh module. Extracts facial landmarks
    and performs face alignment.

    Args:
        static_image_mode (bool, optional):
            Indicates whether to treat input images as separated images(not video-stream). Defaults to True.
        max_num_faces (int, optional):
            Maximum allowed faces to examine in single image. Defaults to 1.
        refine_landmarks (bool, optional):
            Used to reduce jitter across multiple input images. Ignored if `static_image_mode = True`. Defaults to True.
        min_detection_confidence (float, optional):
            Threshold for a detection to considered successfull. Defaults to 0.5.
        mode (str, optional):
            Either ['None' | 'ffhq']. Instructs `estimate_norm` function for face alignment mode. Defaults to "None".
    """

    def __init__(
        self,
        static_image_mode: bool = True,
        max_num_faces: int = 1,
        refine_landmarks: bool = True,
        min_detection_confidence: float = 0.5,
        mode: str = "None",
        persistent: bool = False,
    ):
        self.MediaPipeIds = mediapipe_landmarks.MediaPipeLandmarks
        self.static_image_mode = static_image_mode
        self.max_num_faces = max_num_faces
        self.refine_landmarks = refine_landmarks
        self.min_detection_confidence = min_detection_confidence
        self.mode = mode
        # When persistent, keep a single FaceMesh instance alive across calls.
        # This avoids re-initializing the graph (~50ms) on every frame and, with
        # static_image_mode=False, enables MediaPipe's built-in temporal tracking
        # which both lowers per-frame cost and reduces landmark jitter.
        self.persistent = persistent
        self._face_mesh = None
        # cache of full 468-point landmarks from the last get_face_landmarks
        # call, so downstream consumers (e.g. geometric warp) can reuse them
        # without re-running a second FaceMesh detection.
        self._last_full_landmarks = None

    def _get_centroid(self, landmarks: List[NormalizedLandmark]) -> Tuple[float, float]:
        """Given a set of normalized landmarks/points finds centroid point

        Args:
            landmarks (List[NormalizedLandmark]): List of relative points that form a polygon

        Returns:
            Tuple[float, float]: x,y coordinates of polygon centroid
        """
        x_li = [landmark.x for landmark in landmarks]
        y_li = [landmark.y for landmark in landmarks]
        _len = len(landmarks)
        return sum(x_li) / _len, sum(y_li) / _len

    def get_face_landmarks(self, image: np.ndarray) -> Optional[np.array]:
        """Calls FaceMesh module from Mediapipe and retrieves related landmarks.
        The order of landmarks is important for face alignment

        landmarks: [
            [
                Left Eye,
                Right Eye,
                Nose Tip,
                Left Mouth Tip,
                Right Mouth Tip
            ]
        ]
        Extracted landmarks are normalized points based on width/height of the image

        @Eyes, Mediapipe returns a list of landmarks that forms a polygon
        `_get_centroid` method returns middle point
        @Mouth, Mediapipe returns a list of landmarks that forms a polygon.
        Only edge points are needed, `min/max` on x-axis


        Args:
            image (np.ndarray): [description]

        Returns:
            Optional[np.array]: [description]
        """
        # keypoints for all detected faces
        detection_kpss = []

        if self.persistent:
            # reuse a single long-lived FaceMesh instance (video/camera path)
            if self._face_mesh is None:
                self._face_mesh = mp_face_mesh.FaceMesh(
                    static_image_mode=self.static_image_mode,
                    max_num_faces=self.max_num_faces,
                    refine_landmarks=self.refine_landmarks,
                    min_detection_confidence=self.min_detection_confidence,
                )
            face_mesh = self._face_mesh
            owns_context = False
        else:
            face_mesh = mp_face_mesh.FaceMesh(
                static_image_mode=self.static_image_mode,
                max_num_faces=self.max_num_faces,
                refine_landmarks=self.refine_landmarks,
                min_detection_confidence=self.min_detection_confidence,
            )
            owns_context = True

        try:
            # convert BGR image to RGB before processing.
            detection = face_mesh.process(cv2.cvtColor(image, cv2.COLOR_BGR2RGB))
            if not detection.multi_face_landmarks:
                self._last_full_landmarks = None
                return None

            # get width/height to de-normalize relative points
            height, width, _ = image.shape
            # cache full 468-point landmarks (first face) for reuse by
            # downstream consumers (e.g. geometric feminization warp).
            first = detection.multi_face_landmarks[0]
            self._last_full_landmarks = np.array(
                [[lm.x * width, lm.y * height] for lm in first.landmark],
                dtype=np.float32,
            )
            for face_landmarks in detection.multi_face_landmarks:
                landmark_arr = np.empty((5, 2))
                # left eye: gets landmarks(polygon) and calculates center point
                left_eye = [
                    face_landmarks.landmark[pt]
                    for pt in self.MediaPipeIds.LEFT_EYE_OUTER
                ]
                centroid_left_eye = self._get_centroid(left_eye)
                landmark_arr[0] = np.array(
                    (centroid_left_eye[0] * width, centroid_left_eye[1] * height)
                )

                # right eye: gets landmarks(polygon) and calculates center point
                right_eye = [
                    face_landmarks.landmark[pt]
                    for pt in self.MediaPipeIds.RIGHT_EYE_OUTER
                ]
                centroid_right_eye = self._get_centroid(right_eye)
                landmark_arr[1] = np.array(
                    (centroid_right_eye[0] * width, centroid_right_eye[1] * height)
                )

                # nose tip
                nose_landmark = face_landmarks.landmark[self.MediaPipeIds.NOSE_TIP]
                landmark_arr[2] = np.array(
                    (nose_landmark.x * width, nose_landmark.y * height)
                )

                # mouth region: finds the most left and most right point of outer lips region
                lips_outer_landmarks = [
                    face_landmarks.landmark[pt] for pt in self.MediaPipeIds.LIPS_OUTER
                ]
                mouth_most_left_point = min(lips_outer_landmarks, key=lambda x: x.x)
                mouth_most_right_point = max(lips_outer_landmarks, key=lambda x: x.x)
                landmark_arr[3] = np.array(
                    (
                        mouth_most_left_point.x * width,
                        mouth_most_left_point.y * height,
                    )
                )
                landmark_arr[4] = np.array(
                    (
                        mouth_most_right_point.x * width,
                        mouth_most_right_point.y * height,
                    )
                )
                detection_kpss.append(landmark_arr)

            return np.array(detection_kpss)
        finally:
            if owns_context:
                face_mesh.close()

    def get_last_full_landmarks(self):
        """Return the cached 468-point pixel-space landmarks (first face)
        from the last `get_face_landmarks` call, or None if no face."""
        return self._last_full_landmarks

    def close(self):
        """Release the persistent FaceMesh instance if any."""
        if self._face_mesh is not None:
            self._face_mesh.close()
            self._face_mesh = None

    def get(
        self, image: np.ndarray, crop_size: int, *, build_crops: bool = True
    ) -> Optional[Tuple[List, List]]:
        """Driver method of face alignment

        Args:
            image (np.ndarray): raw cv2 image
            crop_size (int): side length in pixels
            build_crops: return aligned images as well as matrices. When false,
                the crop list is empty; landmark detection and matrix estimation are unchanged.

        Returns:
            Optional[Tuple[List, List]]: List of face aligned images for each detected person
        """
        # gets facial landmarks using Face_Mesh model from MediaPipe
        landmarks = self.get_face_landmarks(image)
        if landmarks is None:
            print("ERROR: No face detected!")
            return None

        align_img_list = []
        M_list = []
        for i in range(landmarks.shape[0]):
            kps = landmarks[i]
            M, _ = face_align.estimate_norm(kps, crop_size, self.mode)
            if build_crops:
                align_img_list.append(cv2.warpAffine(
                    image, M, (crop_size, crop_size), borderValue=0.0
                ))
            M_list.append(M)

        return align_img_list, M_list
