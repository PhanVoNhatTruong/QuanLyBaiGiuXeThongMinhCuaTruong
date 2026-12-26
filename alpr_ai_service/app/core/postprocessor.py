import re
from typing import Dict, List, Optional, Tuple
from alpr_ai_service.app.interfaces.alpr_interfaces import IPlatePostProcessor


class VnPlateFsmPostProcessor(IPlatePostProcessor):
    """
    Vietnamese License Plate Positional FSM (TT58/2020 + TT24/2023 + 4-digit legacy)
    combined with space-optimized Dynamic Programming Levenshtein (O(L) space, SOT320).
    """

    VALID_PROVINCES = set(range(11, 100))
    LEGACY_HCMC_MOTO_PROVINCES = {53, 54, 55, 56, 57, 58}
    BANNED_SERI = {"I", "J", "O", "Q", "W"}

    TO_DIGIT: Dict[str, str] = {
        "O": "0",
        "D": "0",
        "Q": "0",
        "I": "1",
        "L": "1",
        "Z": "7",
        "S": "5",
        "G": "6",
        "B": "8",
        "T": "7",
        "A": "4",
    }

    TO_LETTER: Dict[str, str] = {
        "0": "D",
        "1": "L",
        "2": "Z",
        "5": "S",
        "6": "G",
        "8": "B",
        "7": "Z",
        "4": "A",
        "I": "L",
        "O": "D",
        "Q": "D",
        "J": "L",
        "W": "V",
    }

    POS4_AMBIGUOUS_PAIR: Dict[str, str] = {
        "8": "B",
        "B": "8",
        "0": "D",
        "D": "0",
        "5": "S",
        "S": "5",
        "2": "Z",
        "Z": "2",
        "6": "G",
        "G": "6",
        "1": "L",
        "L": "1",
    }

    @staticmethod
    def strip_plate(text: str) -> str:
        return re.sub(r"[^A-Z0-9]", "", (text or "").upper())

    @staticmethod
    def levenshtein_dp(s1: str, s2: str) -> int:
        """Space-optimized Dynamic Programming Levenshtein distance: O(n*m) time, O(m) space."""
        a = VnPlateFsmPostProcessor.strip_plate(s1)
        b = VnPlateFsmPostProcessor.strip_plate(s2)
        n, m = len(a), len(b)
        if n == 0:
            return m
        if m == 0:
            return n
        if a == b:
            return 0
        prev = list(range(m + 1))
        for i in range(1, n + 1):
            curr = [i] + [0] * m
            ai = a[i - 1]
            for j in range(1, m + 1):
                cost = 0 if ai == b[j - 1] else 1
                curr[j] = min(curr[j - 1] + 1, prev[j] + 1, prev[j - 1] + cost)
            prev = curr
        return prev[m]

    @classmethod
    def _fix_digit(cls, ch: str) -> str:
        if ch.isdigit():
            return ch
        return cls.TO_DIGIT.get(ch, ch)

    @classmethod
    def _fix_letter(cls, ch: str) -> str:
        if ch.isalpha() and ch not in cls.BANNED_SERI:
            return ch
        return cls.TO_LETTER.get(ch, ch)

    @classmethod
    def _format_plate(cls, raw_fixed: str, mode: str) -> str:
        if mode == "moto5":
            return f"{raw_fixed[:2]}-{raw_fixed[2:4]} {raw_fixed[4:7]}.{raw_fixed[7:9]}"
        if mode == "moto4":
            return f"{raw_fixed[:2]}-{raw_fixed[2:4]} {raw_fixed[4:8]}"
        if mode == "car5":
            return f"{raw_fixed[:3]}-{raw_fixed[3:6]}.{raw_fixed[6:8]}"
        if mode == "car4":
            return f"{raw_fixed[:3]}-{raw_fixed[3:7]}"
        return raw_fixed

    @classmethod
    def suggest_top_candidates(
        cls,
        plate: str,
        active_plates: Optional[List[str]],
        max_dist: int = 2,
        top_k: int = 3,
    ) -> List[dict]:
        if not plate or not active_plates:
            return []
        scored: List[Tuple[int, str]] = []
        seen = set()
        for cand in active_plates:
            norm = cls.strip_plate(cand)
            if not norm or norm in seen:
                continue
            seen.add(norm)
            d = cls.levenshtein_dp(plate, cand)
            if d <= max_dist:
                scored.append((d, cand))
        scored.sort(key=lambda item: (item[0], item[1]))
        return [{"plate": p, "distance": d} for d, p in scored[:top_k]]

    def normalize_and_repair(
        self,
        raw_ocr: str,
        active_plates: Optional[List[str]] = None,
        aspect_ratio: float = 1.5,
    ) -> dict:
        cleaned = self.strip_plate(raw_ocr)
        if len(cleaned) < 7:
            return {
                "post_processed_plate": cleaned,
                "final_plate": cleaned,
                "plate_format": 3,
                "valid_vn": False,
                "dual_candidates": [],
                "top_candidates": self.suggest_top_candidates(cleaned, active_plates),
                "is_ev_series": False,
            }

        # Truncate stray edge noise if > 9 chars
        if len(cleaned) > 9:
            cleaned = cleaned[:9]

        # Repair province code (pos 0, 1)
        p0 = self._fix_digit(cleaned[0])
        p1 = self._fix_digit(cleaned[1])
        prov_str = p0 + p1
        prov_num = int(prov_str) if prov_str.isdigit() else 0
        c2 = self._fix_letter(cleaned[2])

        dual_candidates: List[str] = []
        plate_format = 1
        mode = "other"
        fixed = cleaned

        if len(cleaned) == 9:
            # Motorbike 5-digit: TT58 (DD + L + D + DDDDD) or TT24/2023 (DD + L + L + DDDDD)
            c3 = cleaned[3]
            if c3 in self.BANNED_SERI:
                c3 = self._fix_digit(c3)
            tail = "".join(self._fix_digit(ch) for ch in cleaned[4:9])
            fixed = prov_str + c2 + c3 + tail
            mode = "moto5"
            plate_format = 2 if c3.isalpha() else 1

            # Emit Dual-Candidate when position 4 is ambiguous between TT58 digit & TT24 letter
            if c3 in self.POS4_AMBIGUOUS_PAIR:
                alt_c3 = self.POS4_AMBIGUOUS_PAIR[c3]
                if alt_c3 not in self.BANNED_SERI:
                    alt_raw = prov_str + c2 + alt_c3 + tail
                    dual_candidates.append(self._format_plate(alt_raw, "moto5"))
            # Also emit alternate province when pos 0 was 'Z' (7 vs 2)
            if cleaned[0] == "Z":
                alt_raw = "2" + p1 + c2 + c3 + tail
                dual_candidates.append(self._format_plate(alt_raw, "moto5"))

        elif len(cleaned) == 8:
            c3 = cleaned[3]
            is_moto4 = (
                aspect_ratio < 2.1
                and (prov_num in self.LEGACY_HCMC_MOTO_PROVINCES or c3.isalpha())
            )
            if is_moto4:
                if c3 in self.BANNED_SERI:
                    c3 = self._fix_digit(c3)
                tail = "".join(self._fix_digit(ch) for ch in cleaned[4:8])
                fixed = prov_str + c2 + c3 + tail
                mode = "moto4"
                plate_format = 3
            else:
                tail = "".join(self._fix_digit(ch) for ch in cleaned[3:8])
                fixed = prov_str + c2 + tail
                mode = "car5"
                plate_format = 1

        elif len(cleaned) == 7:
            tail = "".join(self._fix_digit(ch) for ch in cleaned[3:7])
            fixed = prov_str + c2 + tail
            mode = "car4"
            plate_format = 3

        primary_formatted = self._format_plate(fixed, mode)
        final_plate = primary_formatted

        # Check if a dual candidate matches an active plate in parking lot (distance 0)
        if active_plates and dual_candidates:
            active_norm = {self.strip_plate(p): p for p in active_plates}
            if self.strip_plate(primary_formatted) not in active_norm:
                for alt in dual_candidates:
                    if self.strip_plate(alt) in active_norm:
                        final_plate = active_norm[self.strip_plate(alt)]
                        plate_format = 2 if final_plate[4:5].isalpha() else 1
                        break

        valid_vn = (
            prov_num in self.VALID_PROVINCES
            and c2.isalpha()
            and c2 not in self.BANNED_SERI
            and mode in {"moto5", "moto4", "car5", "car4"}
        )

        is_ev_series = len(fixed) >= 4 and fixed[2:4] in {"MD", "AA", "AB", "AC"} and mode == "moto5"
        top_cands = self.suggest_top_candidates(final_plate, active_plates, max_dist=2, top_k=3)

        return {
            "post_processed_plate": final_plate,
            "final_plate": final_plate,
            "plate_format": plate_format,
            "valid_vn": valid_vn,
            "dual_candidates": dual_candidates,
            "top_candidates": top_cands,
            "is_ev_series": is_ev_series,
        }