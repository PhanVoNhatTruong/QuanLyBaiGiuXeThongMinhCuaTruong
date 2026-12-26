from typing import List, Tuple
import cv2
import numpy as np
from alpr_ai_service.app.interfaces.alpr_interfaces import IPlateDetector


class YoloOnnxPlateDetector(IPlateDetector):
    """Layer 1 ONNX detector with manual IoU, Greedy NMS (SOT320), and HSV color extraction."""

    def __init__(self, internal_detector, conf_threshold: float = 0.35, iou_threshold: float = 0.45) -> None:
        self._detector = internal_detector
        self._conf_threshold = conf_threshold
        self._iou_threshold = iou_threshold

    @staticmethod
    def compute_iou(box_a: Tuple[int, int, int, int], box_b: Tuple[int, int, int, int]) -> float:
        ax1, ay1, ax2, ay2 = box_a
        bx1, by1, bx2, by2 = box_b
        ix1, iy1 = max(ax1, bx1), max(ay1, by1)
        ix2, iy2 = min(ax2, bx2), min(ay2, by2)
        inter_w = max(0, ix2 - ix1)
        inter_h = max(0, iy2 - iy1)
        inter_area = inter_w * inter_h
        if inter_area <= 0:
            return 0.0
        area_a = max(0, ax2 - ax1) * max(0, ay2 - ay1)
        area_b = max(0, bx2 - bx1) * max(0, by2 - by1)
        union = area_a + area_b - inter_area
        return float(inter_area / union) if union > 0 else 0.0

    @classmethod
    def greedy_nms(
        cls,
        boxes: List[Tuple[int, int, int, int]],
        scores: List[float],
        iou_threshold: float = 0.45,
    ) -> List[int]:
        """Greedy Non-Maximum Suppression: O(M log M + M^2) time, O(M) space."""
        order = sorted(range(len(scores)), key=lambda idx: scores[idx], reverse=True)
        keep: List[int] = []
        while order:
            best = order.pop(0)
            keep.append(best)
            order = [i for i in order if cls.compute_iou(boxes[best], boxes[i]) <= iou_threshold]
        return keep

    @staticmethod
    def extract_core_hsv_color(image: np.ndarray, plate_bbox: Tuple[int, int, int, int]) -> str:
        """Extract dominant HSV color from vehicle body region above/around the plate."""
        h, w = image.shape[:2]
        x1, y1, x2, y2 = plate_bbox
        pw = max(1, x2 - x1)
        ph = max(1, y2 - y1)

        # Sample vehicle core region just above the plate (or expand around if near top)
        rx1 = max(0, int(x1 - pw * 0.4))
        rx2 = min(w, int(x2 + pw * 0.4))
        ry1 = max(0, int(y1 - ph * 2.2))
        ry2 = max(0, int(y1 - ph * 0.15))
        if ry2 - ry1 < 10 or rx2 - rx1 < 10:
            rx1 = max(0, int(x1 - pw * 0.5))
            rx2 = min(w, int(x2 + pw * 0.5))
            ry1 = max(0, int(y1 - ph * 0.5))
            ry2 = min(h, int(y2 + ph * 0.5))

        roi = image[ry1:ry2, rx1:rx2]
        if roi.size == 0:
            return "Kh\u00e1c"

        hsv = cv2.cvtColor(roi, cv2.COLOR_BGR2HSV)
        h_ch = hsv[:, :, 0].astype(np.float32)
        s_ch = hsv[:, :, 1].astype(np.float32)
        v_ch = hsv[:, :, 2].astype(np.float32)

        med_s = float(np.median(s_ch))
        med_v = float(np.median(v_ch))

        # Low-saturation neutral colors
        if med_s < 42:
            if med_v < 65:
                return "\u0110en"
            if med_v < 140:
                return "X\u00e1m"
            if med_v < 195:
                return "B\u1ea1c"
            return "Tr\u1eafng"

        # Saturated chromatic colors
        sat_mask = s_ch >= 42
        dom_h = float(np.median(h_ch[sat_mask])) if np.any(sat_mask) else float(np.median(h_ch))
        if dom_h < 12 or dom_h >= 165:
            return "\u0110\u1ecf"
        if dom_h < 34:
            return "V\u00e0ng"
        if dom_h < 130:
            return "Xanh"
        return "Kh\u00e1c"

    def detect_plates(self, image: np.ndarray) -> List[dict]:
        h, w = image.shape[:2]
        raw_dets = self._detector.predict(image)
        if not raw_dets:
            return []

        boxes: List[Tuple[int, int, int, int]] = []
        scores: List[float] = []
        for d in raw_dets:
            conf = float(getattr(d, "confidence", 0.0))
            if conf < self._conf_threshold:
                continue
            bb = d.bounding_box
            x1 = max(0, int(bb.x1))
            y1 = max(0, int(bb.y1))
            x2 = min(w, int(bb.x2))
            y2 = min(h, int(bb.y2))
            if x2 > x1 + 4 and y2 > y1 + 4:
                boxes.append((x1, y1, x2, y2))
                scores.append(conf)

        if not boxes:
            return []

        kept_indices = self.greedy_nms(boxes, scores, self._iou_threshold)
        results: List[dict] = []
        for idx in kept_indices:
            x1, y1, x2, y2 = boxes[idx]
            pw = max(1, x2 - x1)
            ph = max(1, y2 - y1)
            aspect = float(pw / ph)
            vehicle_type_code = "LP03" if aspect >= 2.2 else "LP01"
            color_name = self.extract_core_hsv_color(image, (x1, y1, x2, y2))
            results.append(
                {
                    "bbox": [x1, y1, x2, y2],
                    "confidence": round(scores[idx] * 100.0, 2),
                    "aspect_ratio": round(aspect, 3),
                    "vehicle_type_code": vehicle_type_code,
                    "dominant_color": color_name,
                }
            )
        return results