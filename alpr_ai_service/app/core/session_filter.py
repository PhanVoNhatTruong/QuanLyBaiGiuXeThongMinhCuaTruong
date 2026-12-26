import time
from typing import Dict, List, Optional
from alpr_ai_service.app.interfaces.alpr_interfaces import ISessionFilter
from alpr_ai_service.app.core.postprocessor import VnPlateFsmPostProcessor


class PlateSessionCooldownFilter(ISessionFilter):
    """Hash-table cooldown session filter (5-10s) with Levenshtein <= 1 fuzzy merge."""

    def __init__(self, cooldown_sec: float = 7.0) -> None:
        self._cooldown_sec = cooldown_sec
        self._recent_cache: Dict[str, dict] = {}

    def update_and_check(self, plate: str, confidence: float, now_ts: Optional[float] = None) -> bool:
        ts = time.monotonic() if now_ts is None else now_ts
        key = VnPlateFsmPostProcessor.strip_plate(plate)
        if not key:
            return False

        matched_key = None
        if key in self._recent_cache:
            matched_key = key
        else:
            for existing_key, entry in self._recent_cache.items():
                if ts - entry["last_seen"] <= self._cooldown_sec:
                    if VnPlateFsmPostProcessor.levenshtein_dp(key, existing_key) <= 1:
                        matched_key = existing_key
                        break

        if matched_key is not None:
            entry = self._recent_cache[matched_key]
            if ts - entry["last_seen"] <= self._cooldown_sec:
                entry["last_seen"] = ts
                if confidence > entry["confidence"]:
                    entry["plate"] = plate
                    entry["confidence"] = confidence
                return False  # Duplicate frame inside cooldown window

        self._recent_cache[key] = {
            "plate": plate,
            "confidence": confidence,
            "first_seen": ts,
            "last_seen": ts,
        }
        return True  # New session event

    def flush_ready_sessions(self, now_ts: Optional[float] = None) -> List[dict]:
        ts = time.monotonic() if now_ts is None else now_ts
        expired = [k for k, v in self._recent_cache.items() if ts - v["last_seen"] > self._cooldown_sec]
        flushed = [self._recent_cache.pop(k) for k in expired]
        return flushed