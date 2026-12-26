import os
import sys
import tempfile
from pathlib import Path
from typing import List, Tuple
import cv2
import numpy as np

PROJECT_ROOT = Path(__file__).resolve().parents[2]
if str(PROJECT_ROOT) not in sys.path:
    sys.path.insert(0, str(PROJECT_ROOT))

from alpr_ai_service.app.interfaces.alpr_interfaces import IPlateDetector, IPlateOcrEngine
from alpr_ai_service.app.core.detector import YoloOnnxPlateDetector
from alpr_ai_service.app.core.pipeline import AlprGatePipeline
from alpr_ai_service.app.core.postprocessor import VnPlateFsmPostProcessor
from alpr_ai_service.app.core.ring_buffer import FrameRingBuffer
from alpr_ai_service.app.core.session_filter import PlateSessionCooldownFilter


class _StubVideoDetector(IPlateDetector):
    def __init__(self, state: dict) -> None:
        self._state = state

    def detect_plates(self, image: np.ndarray) -> List[dict]:
        idx = self._state["sampled_idx"]
        self._state["current_idx"] = idx
        self._state["sampled_idx"] = idx + 1
        return [
            {
                "bbox": [40, 40, 180, 120],
                "det_conf": 0.96,
                "aspect_ratio": 1.4,
                "vehicle_type_code": "LP01",
                "dominant_color": "Tr\u1eafng",
            }
        ]


class _StubVideoOcr(IPlateOcrEngine):
    def __init__(self, state: dict, readings: List[Tuple[str, float]]) -> None:
        self._state = state
        self._readings = readings

    def recognize_plate(self, crop: np.ndarray) -> Tuple[str, float]:
        idx = min(self._state["current_idx"], len(self._readings) - 1)
        return self._readings[idx]


def _run_synthetic_video_dedup_test() -> None:
    # 6 sampled frames at 3 FPS from a 30-frame 15-FPS clip in %TEMP%:
    # Frames 0,5,10 -> Vehicle 1 (with 1-char OCR noise merged via Levenshtein <= 1, keeping 97.8% best read)
    # Frames 15,20,25 -> Vehicle 2 (with B/S OCR confusion repaired by TT24 FSM, keeping 98.6% best read)
    readings = [
        ("79N266139", 84.0),
        ("79N266134", 97.8),
        ("79N266134", 93.5),
        ("79AA12B4S", 91.0),
        ("79AA12845", 98.6),
        ("79AA12845", 95.0),
    ]
    tmp_fd, tmp_mp4 = tempfile.mkstemp(prefix="alpr_ut_vid_", suffix=".mp4")
    os.close(tmp_fd)
    try:
        fourcc = cv2.VideoWriter_fourcc(*"mp4v")
        writer = cv2.VideoWriter(tmp_mp4, fourcc, 15.0, (240, 160))
        assert writer.isOpened(), "cv2.VideoWriter failed to open synthetic .mp4 in %TEMP%"
        for i in range(30):
            frame = np.full((160, 240, 3), 210, dtype=np.uint8)
            cv2.rectangle(frame, (40, 40), (180, 120), (25, 25, 25), 2)
            cv2.putText(frame, f"F{i:02d}", (60, 90), cv2.FONT_HERSHEY_SIMPLEX, 0.8, (10, 10, 10), 2)
            writer.write(frame)
        writer.release()

        state = {"sampled_idx": 0, "current_idx": 0}
        pipe = AlprGatePipeline(
            detector=_StubVideoDetector(state),
            ocr_engine=_StubVideoOcr(state, readings),
            cooldown_sec=7.0,
        )
        res = pipe.process_video(tmp_mp4, sample_fps=3.0, enable_preprocess=True, enable_fsm=True, include_images=True)
        assert res["total_video_frames"] == 30
        assert res["sampled_frames"] == 6
        assert res["detected_frames"] == 6
        assert res["deduplicated_count"] == 2
        assert res["events"][0]["final_plate"] == "79-N2 661.34" and abs(res["events"][0]["confidence"] - 97.8) < 1e-3
        assert res["events"][1]["final_plate"] == "79-AA 128.45" and abs(res["events"][1]["confidence"] - 98.6) < 1e-3
        assert res["events"][0]["frame_hits"] == 3 and res["events"][1]["frame_hits"] == 3
        assert bool(res["best_annotated_image_base64"]) and bool(res["best_crop_image_base64"])
    finally:
        if os.path.exists(tmp_mp4):
            os.unlink(tmp_mp4)



def _run_pipeline_regression_tests() -> None:
    from alpr_ai_service.app.core.pipeline import AlprGatePipeline

    class _MultiBoxDetector(IPlateDetector):
        def __init__(self, boxes: List[dict]) -> None:
            self._boxes = boxes

        def detect_plates(self, image: np.ndarray) -> List[dict]:
            return list(self._boxes)

    class _SeqOcr(IPlateOcrEngine):
        def __init__(self, seq: List[Tuple[str, float]]) -> None:
            self._seq = list(seq)
            self._i = 0

        def recognize_plate(self, crop: np.ndarray) -> Tuple[str, float]:
            val = self._seq[min(self._i, len(self._seq) - 1)]
            self._i += 1
            return val

    frame = np.full((240, 320, 3), 200, dtype=np.uint8)
    box1 = {"bbox": [20, 20, 120, 100], "det_conf": 0.7853, "aspect_ratio": 1.35, "vehicle_type_code": "LP01", "dominant_color": "Tr\u1eafng"}
    box2 = {"bbox": [160, 20, 280, 100], "det_conf": 0.91, "aspect_ratio": 3.0, "vehicle_type_code": "LP03", "dominant_color": "\u0110\u1ecf"}

    # (a) Empty OCR must report confidence == 0.0 (never leak YOLO det_conf)
    pipe_empty = AlprGatePipeline(detector=_MultiBoxDetector([box1]), ocr_engine=_SeqOcr([("", 78.53)]))
    res_empty = pipe_empty.process_image(frame, enable_preprocess=False, enable_fsm=True, include_images=False)
    assert res_empty["raw_ocr"] == "" and res_empty["confidence"] == 0.0, f"EMPTY CONF FAIL: {res_empty}"

    # (b) Fallback to next detected box when first box yields empty OCR
    pipe_fb = AlprGatePipeline(detector=_MultiBoxDetector([box1, box2]), ocr_engine=_SeqOcr([("", 78.53), ("30M24688", 96.5)]))
    res_fb = pipe_fb.process_image(frame, enable_preprocess=False, enable_fsm=True, include_images=False)
    assert res_fb["final_plate"] == "30M-246.88" and res_fb["confidence"] == 96.5, f"FALLBACK FAIL: {res_fb}"

    # (c) 7-char 2-line square car plate (car4) must map to LP03 (car), not LP01 (motorbike)
    pipe_car4 = AlprGatePipeline(detector=_MultiBoxDetector([box1]), ocr_engine=_SeqOcr([("95A0699", 91.0)]))
    res_car4 = pipe_car4.process_image(frame, enable_preprocess=False, enable_fsm=True, include_images=False)
    assert res_car4["final_plate"] == "95A-0699" and res_car4["vehicle_type_code"] == "LP03", f"CAR4 TYPE FAIL: {res_car4}"


def run_all_tests() -> None:
    fsm = VnPlateFsmPostProcessor()

    # 1. All synthetic OCR confusion cases from DB_NhanDienBienSo.sql
    cases = [
        ("79AA12B4S", [], 1.4, "79-AA 128.45"),
        ("79A8O5678", ["79-AB 056.78"], 1.4, "79-AB 056.78"),
        ("79Z1O45OO", [], 1.4, "79-Z1 045.00"),
        ("Z9AC2O911", [], 1.4, "79-AC 209.11"),
        ("79N1999B8", [], 1.4, "79-N1 999.88"),
        ("79N1234S6", [], 1.4, "79-N1 234.56"),
        ("54P72138", [], 1.4, "54-P7 2138"),
        ("30A33918", [], 3.5, "30A-339.18"),
        ("79A51239", [], 1.5, "79A-512.39"),
    ]
    for raw, active, aspect, expected in cases:
        res = fsm.normalize_and_repair(raw, active_plates=active, aspect_ratio=aspect)
        got = res["final_plate"]
        assert got == expected, f"FSM FAIL for {raw}: expected={expected}, got={got}"

    # 2. Levenshtein DP tests
    assert fsm.levenshtein_dp("79-N1 999.88", "79-N1 999.88") == 0
    assert fsm.levenshtein_dp("79-N1 999.88", "79-N1 999.89") == 1
    assert fsm.levenshtein_dp("79-Z1 045.00", "79-Z1 045.67") == 2

    # 3. IoU & Greedy NMS tests
    iou = YoloOnnxPlateDetector.compute_iou((0, 0, 100, 100), (50, 0, 150, 100))
    assert abs(iou - (5000.0 / 15000.0)) < 1e-6
    kept = YoloOnnxPlateDetector.greedy_nms(
        [(0, 0, 100, 100), (5, 5, 102, 102), (200, 200, 300, 260)],
        [0.95, 0.80, 0.90],
        iou_threshold=0.45,
    )
    assert kept == [0, 2], f"NMS FAIL: got {kept}"

    # 4. Capacity-1 FrameRingBuffer overwrite test
    buf = FrameRingBuffer()
    buf.push_frame(np.zeros((10, 10, 3), dtype=np.uint8))
    buf.push_frame(np.ones((10, 10, 3), dtype=np.uint8) * 255)
    latest = buf.pop_latest()
    assert latest is not None and int(latest[0, 0, 0]) == 255
    assert buf.pop_latest() is None

    # 5. Cooldown session filter fuzzy dedup test
    filt = PlateSessionCooldownFilter(cooldown_sec=7.0)
    assert filt.update_and_check("79-N2 661.34", 92.0, now_ts=100.0) is True
    assert filt.update_and_check("79-N2 661.39", 97.5, now_ts=102.0) is False  # Levenshtein = 1 inside window
    assert filt.update_and_check("79-N2 661.34", 98.0, now_ts=110.0) is True   # Expired cooldown
    flushed = filt.flush_ready_sessions(now_ts=120.0)
    assert len(flushed) == 1

    # 6. Multi-frame synthetic video pipeline & session deduplication test
    _run_synthetic_video_dedup_test()
    _run_pipeline_regression_tests()

    print("ALL_UNIT_TESTS_PASSED: FSM(9/9) + Levenshtein + IoU/NMS + RingBuffer + CooldownFilter + VideoDedup")


if __name__ == "__main__":
    run_all_tests()