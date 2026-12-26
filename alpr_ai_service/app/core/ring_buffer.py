import threading
from typing import Optional
import numpy as np
from alpr_ai_service.app.interfaces.alpr_interfaces import IVideoFrameBuffer


class FrameRingBuffer(IVideoFrameBuffer):
    """Capacity-1 overwrite ring buffer: O(1) push/pop, O(W*H) fixed memory."""

    def __init__(self) -> None:
        self._slot: Optional[np.ndarray] = None
        self._lock = threading.Lock()

    def push_frame(self, frame: np.ndarray) -> None:
        with self._lock:
            self._slot = frame

    def pop_latest(self) -> Optional[np.ndarray]:
        with self._lock:
            frame = self._slot
            self._slot = None
            return frame