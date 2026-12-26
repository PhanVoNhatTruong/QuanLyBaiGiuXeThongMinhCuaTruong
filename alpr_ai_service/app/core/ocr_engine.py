from typing import Any, Tuple
import numpy as np
from alpr_ai_service.app.interfaces.alpr_interfaces import IPlateOcrEngine


class OnnxPlateOcr(IPlateOcrEngine):
    """Layer 2 ONNX OCR engine wrapping fast-alpr cct-xs-v2-global-model on CPU."""

    def __init__(self, internal_ocr) -> None:
        self._ocr = internal_ocr

    @staticmethod
    def avg_confidence(conf: Any) -> float:
        """Safe confidence helper handling list[float], float, or None -> percentage 0..100."""
        if conf is None:
            return 0.0
        if isinstance(conf, (list, tuple)):
            vals = [float(x) for x in conf if x is not None]
            score = (sum(vals) / len(vals)) if vals else 0.0
        else:
            score = float(conf)
        if score <= 1.0:
            score *= 100.0
        return round(max(0.0, min(100.0, score)), 2)

    def recognize_plate(self, crop: np.ndarray) -> Tuple[str, float]:
        if crop is None or crop.size == 0:
            return "", 0.0
        res = self._ocr.predict(crop)
        if res is None:
            return "", 0.0
        text = getattr(res, "text", "") or ""
        conf = getattr(res, "confidence", 0.0)
        return str(text).strip().upper(), self.avg_confidence(conf)