import base64
import time
from typing import List, Optional, Tuple
import cv2
import numpy as np
from fast_alpr import ALPR

from alpr_ai_service.app.interfaces.alpr_interfaces import (
    IPlateDetector,
    IPlateOcrEngine,
    IPlatePostProcessor,
    IPlatePreprocessor,
    ISessionFilter,
    IVideoFrameBuffer,
)
from alpr_ai_service.app.core.detector import YoloOnnxPlateDetector
from alpr_ai_service.app.core.ocr_engine import OnnxPlateOcr
from alpr_ai_service.app.core.postprocessor import VnPlateFsmPostProcessor
from alpr_ai_service.app.core.preprocessor import PlatePreprocessor
from alpr_ai_service.app.core.ring_buffer import FrameRingBuffer
from alpr_ai_service.app.core.session_filter import PlateSessionCooldownFilter


class AlprGatePipeline:
    """Facade orchestrating all OOP ALPR stages (SOT331 Dependency Injection)."""

    def __init__(
        self,
        detector: Optional[IPlateDetector] = None,
        preprocessor: Optional[IPlatePreprocessor] = None,
        ocr_engine: Optional[IPlateOcrEngine] = None,
        postprocessor: Optional[IPlatePostProcessor] = None,
        frame_buffer: Optional[IVideoFrameBuffer] = None,
        session_filter: Optional[ISessionFilter] = None,
        cooldown_sec: float = 7.0,
    ) -> None:
        if detector is None or ocr_engine is None:
            alpr_bundle = ALPR(
                detector_model="yolo-v9-t-384-license-plate-end2end",
                ocr_model="cct-xs-v2-global-model",
                ocr_device="cpu",
            )
            detector = detector or YoloOnnxPlateDetector(alpr_bundle.detector)
            ocr_engine = ocr_engine or OnnxPlateOcr(alpr_bundle.ocr)

        self._cooldown_sec = float(cooldown_sec)
        self._buffer: IVideoFrameBuffer = frame_buffer or FrameRingBuffer()
        self._session_filter: ISessionFilter = session_filter or PlateSessionCooldownFilter(cooldown_sec=self._cooldown_sec)
        self._detector: IPlateDetector = detector
        self._preprocessor: IPlatePreprocessor = preprocessor or PlatePreprocessor()
        self._ocr: IPlateOcrEngine = ocr_engine
        self._postprocessor: IPlatePostProcessor = postprocessor or VnPlateFsmPostProcessor()

    @staticmethod
    def _encode_jpg_b64(img: np.ndarray, max_width: int = 800, quality: int = 82) -> str:
        if img is None or img.size == 0:
            return ""
        h, w = img.shape[:2]
        if w > max_width:
            scale = max_width / float(w)
            img = cv2.resize(img, (max_width, max(1, int(h * scale))), interpolation=cv2.INTER_AREA)
        ok, buf = cv2.imencode(".jpg", img, [int(cv2.IMWRITE_JPEG_QUALITY), quality])
        if not ok:
            return ""
        return base64.b64encode(buf.tobytes()).decode("ascii")

    @classmethod
    def _encode_annotated_pair(
        cls,
        frame: np.ndarray,
        chosen_crop: Optional[np.ndarray],
        bbox: List[int],
        final_plate: str,
        chosen_conf: float,
    ) -> Tuple[Optional[str], Optional[str]]:
        if len(bbox) != 4:
            return None, cls._encode_jpg_b64(frame, max_width=900, quality=82)
        x1, y1, x2, y2 = bbox
        annotated = frame.copy()
        cv2.rectangle(annotated, (x1, y1), (x2, y2), (0, 220, 0), 3)
        label = f"{final_plate} ({chosen_conf:.1f}%)"
        cv2.putText(
            annotated,
            label,
            (x1, max(24, y1 - 10)),
            cv2.FONT_HERSHEY_SIMPLEX,
            0.75,
            (0, 220, 0),
            2,
            cv2.LINE_AA,
        )
        crop_b64 = cls._encode_jpg_b64(chosen_crop, max_width=320, quality=90) if chosen_crop is not None else None
        ann_b64 = cls._encode_jpg_b64(annotated, max_width=900, quality=82)
        return crop_b64, ann_b64

    def _analyze_frame(
        self,
        frame: np.ndarray,
        t0: float,
        enable_preprocess: bool = True,
        enable_fsm: bool = True,
        active_plates: Optional[List[str]] = None,
    ) -> Tuple[dict, Optional[np.ndarray]]:
        detections = self._detector.detect_plates(frame)
        if not detections:
            latency_ms = int(round((time.perf_counter() - t0) * 1000))
            return {
                "detected": False,
                "raw_ocr": "",
                "post_processed_plate": "",
                "final_plate": "",
                "confidence": 0.0,
                "latency_ms": latency_ms,
                "image_condition": 5,
                "plate_format": 3,
                "vehicle_type_code": "LP01",
                "fuel_type": 1,
                "dominant_color": "Kh\u00e1c",
                "bbox": [],
                "dual_candidates": [],
                "top_candidates": [],
                "crop_image_base64": None,
                "annotated_image_base64": None,
            }, None

        best = detections[0]
        prep = None
        chosen_text, chosen_conf = "", 0.0
        chosen_crop = None
        for det in detections[:3]:
            dx1, dy1, dx2, dy2 = det["bbox"]
            dcrop = frame[dy1:dy2, dx1:dx2]
            dprep = self._preprocessor.preprocess_plate(dcrop, enable_preprocess=enable_preprocess)
            raw_text, raw_conf = self._ocr.recognize_plate(dprep["raw_crop"])

            ctext = raw_text.strip()
            cconf = raw_conf if ctext else 0.0
            ccrop = dprep["raw_crop"]
            if enable_preprocess and dprep["image_condition"] in (2, 3, 4):
                enh_text, enh_conf = self._ocr.recognize_plate(dprep["enhanced_crop"])
                enh_clean = enh_text.strip()
                if enh_clean and (
                    enh_conf > cconf + 1.5
                    or len(VnPlateFsmPostProcessor.strip_plate(enh_clean)) > len(VnPlateFsmPostProcessor.strip_plate(ctext))
                ):
                    ctext, cconf = enh_clean, enh_conf
                    ccrop = dprep["enhanced_crop"]
            if prep is None or (ctext and not chosen_text):
                best = det
                prep = dprep
                chosen_text, chosen_conf = ctext, cconf
                chosen_crop = ccrop
            if chosen_text:
                break
        x1, y1, x2, y2 = best["bbox"]
        crop = frame[y1:y2, x1:x2]

        if enable_fsm:
            fsm_res = self._postprocessor.normalize_and_repair(
                chosen_text,
                active_plates=active_plates,
                aspect_ratio=best["aspect_ratio"],
            )
            post_plate = fsm_res["post_processed_plate"]
            final_plate = fsm_res["final_plate"]
            plate_format = fsm_res["plate_format"]
            dual_cands = fsm_res["dual_candidates"]
            top_cands = fsm_res["top_candidates"]
            fuel_type = 2 if (fsm_res["is_ev_series"] and best["vehicle_type_code"] == "LP01") else 1
        else:
            post_plate = chosen_text
            final_plate = chosen_text
            plate_format = 3
            dual_cands = []
            top_cands = []
            fuel_type = 1

        # Refine vehicle_type_code from plate format (car5/car4 -> LP03 even on 2-line rear car plate)
        vehicle_type_code = best["vehicle_type_code"]
        stripped_len = len(VnPlateFsmPostProcessor.strip_plate(final_plate))
        if stripped_len in (7, 8) and "-" in final_plate and final_plate.index("-") == 3:
            vehicle_type_code = "LP03"
        elif stripped_len == 9:
            vehicle_type_code = "LP01"

        latency_ms = int(round((time.perf_counter() - t0) * 1000))
        return {
            "detected": True,
            "raw_ocr": chosen_text,
            "post_processed_plate": post_plate,
            "final_plate": final_plate,
            "confidence": chosen_conf,
            "latency_ms": latency_ms,
            "image_condition": prep["image_condition"],
            "plate_format": plate_format,
            "vehicle_type_code": vehicle_type_code,
            "fuel_type": fuel_type,
            "dominant_color": best["dominant_color"],
            "bbox": [x1, y1, x2, y2],
            "dual_candidates": dual_cands,
            "top_candidates": top_cands,
            "crop_image_base64": None,
            "annotated_image_base64": None,
        }, chosen_crop

    def process_image(
        self,
        image: np.ndarray,
        enable_preprocess: bool = True,
        enable_fsm: bool = True,
        active_plates: Optional[List[str]] = None,
        include_images: bool = True,
    ) -> dict:
        t0 = time.perf_counter()
        self._buffer.push_frame(image)
        frame = self._buffer.pop_latest()
        if frame is None:
            return {"detected": False, "latency_ms": 0}

        res, chosen_crop = self._analyze_frame(
            frame,
            t0=t0,
            enable_preprocess=enable_preprocess,
            enable_fsm=enable_fsm,
            active_plates=active_plates,
        )
        if include_images:
            if res["detected"]:
                crop_b64, ann_b64 = self._encode_annotated_pair(
                    frame,
                    chosen_crop,
                    res["bbox"],
                    res["final_plate"],
                    res["confidence"],
                )
                res["crop_image_base64"] = crop_b64
                res["annotated_image_base64"] = ann_b64
            else:
                res["annotated_image_base64"] = self._encode_jpg_b64(frame)
        return res

    def process_video(
        self,
        video_path: str,
        sample_fps: float = 3.0,
        enable_preprocess: bool = True,
        enable_fsm: bool = True,
        active_plates: Optional[List[str]] = None,
        include_images: bool = True,
    ) -> dict:
        """Read video sampled at ~3 FPS via FrameRingBuffer and coalesce turns via PlateSessionCooldownFilter."""
        t0 = time.perf_counter()
        cap = cv2.VideoCapture(video_path)
        if not cap.isOpened():
            raise ValueError("Unsupported or corrupted video file")

        try:
            src_fps = float(cap.get(cv2.CAP_PROP_FPS) or 0.0)
            if src_fps <= 0.1 or src_fps > 240.0 or np.isnan(src_fps):
                src_fps = 15.0
            target_fps = max(0.5, float(sample_fps))
            stride = max(1, int(round(src_fps / target_fps)))

            # Ensure clean session window at start of clip processing
            self._session_filter.flush_ready_sessions(now_ts=1e12)

            total_frames = 0
            sampled_frames = 0
            detected_frames = 0
            frame_idx = 0
            last_ts = 0.0
            last_sampled_frame: Optional[np.ndarray] = None
            open_sessions: List[dict] = []
            completed_sessions: List[dict] = []

            def move_expired_sessions(flushed_entries: List[dict]) -> None:
                for fl in flushed_entries:
                    fl_key = VnPlateFsmPostProcessor.strip_plate(str(fl.get("plate", "")))
                    fl_first = float(fl.get("first_seen", -1.0))
                    match_idx = None
                    for idx, s in enumerate(open_sessions):
                        if abs(s["first_seen_ts"] - fl_first) < 1e-6:
                            match_idx = idx
                            break
                        if fl_key and (
                            s["key"] == fl_key or VnPlateFsmPostProcessor.levenshtein_dp(fl_key, s["key"]) <= 1
                        ):
                            match_idx = idx
                            break
                    if match_idx is not None:
                        completed_sessions.append(open_sessions.pop(match_idx))

            while True:
                ok, raw_frame = cap.read()
                if not ok or raw_frame is None:
                    break
                total_frames += 1
                cur_idx = frame_idx
                frame_idx += 1
                if cur_idx % stride != 0:
                    continue

                frame_ts = cur_idx / src_fps
                last_ts = frame_ts
                sampled_frames += 1

                expired = self._session_filter.flush_ready_sessions(now_ts=frame_ts)
                if expired:
                    move_expired_sessions(expired)

                self._buffer.push_frame(raw_frame)
                frame = self._buffer.pop_latest()
                if frame is None:
                    continue
                last_sampled_frame = frame

                frame_t0 = time.perf_counter()
                res, chosen_crop = self._analyze_frame(
                    frame,
                    t0=frame_t0,
                    enable_preprocess=enable_preprocess,
                    enable_fsm=enable_fsm,
                    active_plates=active_plates,
                )
                if not res["detected"]:
                    continue

                plate_key = VnPlateFsmPostProcessor.strip_plate(res["final_plate"])
                if not plate_key:
                    continue

                detected_frames += 1
                is_new = self._session_filter.update_and_check(
                    res["final_plate"],
                    res["confidence"],
                    now_ts=frame_ts,
                )
                if is_new:
                    open_sessions.append(
                        {
                            "key": plate_key,
                            "best_res": res,
                            "best_frame": frame,
                            "best_crop": chosen_crop,
                            "frame_hits": 1,
                            "first_seen_ts": frame_ts,
                            "last_seen_ts": frame_ts,
                        }
                    )
                else:
                    target_s = None
                    for s in open_sessions:
                        if s["key"] == plate_key or VnPlateFsmPostProcessor.levenshtein_dp(plate_key, s["key"]) <= 1:
                            target_s = s
                            break
                    if target_s is not None:
                        target_s["frame_hits"] += 1
                        target_s["last_seen_ts"] = frame_ts
                        if res["confidence"] > target_s["best_res"]["confidence"]:
                            target_s["best_res"] = res
                            target_s["best_frame"] = frame
                            target_s["best_crop"] = chosen_crop
                            target_s["key"] = plate_key

            if total_frames == 0:
                raise ValueError("Uploaded video contains 0 readable frames")

            self._session_filter.flush_ready_sessions(now_ts=last_ts + self._cooldown_sec + 1000.0)
            completed_sessions.extend(open_sessions)
            open_sessions.clear()
            completed_sessions.sort(key=lambda s: s["first_seen_ts"])

            events: List[dict] = []
            for s in completed_sessions:
                ev = dict(s["best_res"])
                if include_images:
                    crop_b64, ann_b64 = self._encode_annotated_pair(
                        s["best_frame"],
                        s["best_crop"],
                        ev["bbox"],
                        ev["final_plate"],
                        ev["confidence"],
                    )
                    ev["crop_image_base64"] = crop_b64
                    ev["annotated_image_base64"] = ann_b64
                ev["frame_hits"] = s["frame_hits"]
                ev["first_seen_sec"] = round(s["first_seen_ts"], 2)
                ev["last_seen_sec"] = round(s["last_seen_ts"], 2)
                events.append(ev)

            best_ann_b64: Optional[str] = None
            best_crop_b64: Optional[str] = None
            if events:
                best_ev = max(events, key=lambda e: float(e["confidence"]))
                best_ann_b64 = best_ev.get("annotated_image_base64")
                best_crop_b64 = best_ev.get("crop_image_base64")
            elif include_images and last_sampled_frame is not None:
                best_ann_b64 = self._encode_jpg_b64(last_sampled_frame, max_width=900, quality=82)

            total_latency_ms = int(round((time.perf_counter() - t0) * 1000))
            return {
                "total_video_frames": total_frames,
                "sampled_frames": sampled_frames,
                "detected_frames": detected_frames,
                "deduplicated_count": len(events),
                "sample_fps": round(src_fps / stride, 2),
                "cooldown_sec": self._cooldown_sec,
                "latency_ms": total_latency_ms,
                "events": events,
                "best_annotated_image_base64": best_ann_b64,
                "best_crop_image_base64": best_crop_b64,
            }
        finally:
            cap.release()