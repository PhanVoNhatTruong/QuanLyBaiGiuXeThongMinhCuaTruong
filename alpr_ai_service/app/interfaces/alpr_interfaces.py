from abc import ABC, abstractmethod
from typing import Any, List, Optional, Tuple
import numpy as np


class IVideoFrameBuffer(ABC):
    """Capacity-1 ring buffer interface (INS326) for real-time RTSP streams."""

    @abstractmethod
    def push_frame(self, frame: np.ndarray) -> None:
        pass

    @abstractmethod
    def pop_latest(self) -> Optional[np.ndarray]:
        pass


class ISessionFilter(ABC):
    """Hash-table cooldown deduplicator interface (INS326)."""

    @abstractmethod
    def update_and_check(self, plate: str, confidence: float, now_ts: Optional[float] = None) -> bool:
        pass

    @abstractmethod
    def flush_ready_sessions(self, now_ts: Optional[float] = None) -> List[dict]:
        pass


class IPlateDetector(ABC):
    """Layer 1 AI interface: license plate localization + HSV color extraction."""

    @abstractmethod
    def detect_plates(self, image: np.ndarray) -> List[dict]:
        pass


class IPlatePreprocessor(ABC):
    """Image enhancement interface: Gamma LUT, CLAHE + Integral Threshold, Deskew."""

    @abstractmethod
    def preprocess_plate(self, crop: np.ndarray, enable_preprocess: bool = True) -> dict:
        pass


class IPlateOcrEngine(ABC):
    """Layer 2 AI interface: ONNX OCR recognition."""

    @abstractmethod
    def recognize_plate(self, crop: np.ndarray) -> Tuple[str, float]:
        pass


class IPlatePostProcessor(ABC):
    """Deterministic Vietnamese plate FSM (TT58 & TT24/2023) + Levenshtein DP interface."""

    @abstractmethod
    def normalize_and_repair(
        self,
        raw_ocr: str,
        active_plates: Optional[List[str]] = None,
        aspect_ratio: float = 1.5,
    ) -> dict:
        pass