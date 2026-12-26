from typing import Tuple
import cv2
import numpy as np
from alpr_ai_service.app.interfaces.alpr_interfaces import IPlatePreprocessor


class PlatePreprocessor(IPlatePreprocessor):
    """Manual Gamma LUT O(1)/pixel, CLAHE + Integral Image Adaptive Threshold, and Deskew."""

    def __init__(self) -> None:
        self._gamma_lut_night = self._build_gamma_lut(0.60)
        self._gamma_lut_glare = self._build_gamma_lut(1.55)
        self._clahe = cv2.createCLAHE(clipLimit=2.0, tileGridSize=(8, 8))

    @staticmethod
    def _build_gamma_lut(gamma: float) -> np.ndarray:
        idx = np.arange(256, dtype=np.float32) / 255.0
        lut = np.clip(np.power(idx, gamma) * 255.0, 0, 255).astype(np.uint8)
        return lut

    def apply_gamma_lut(self, gray: np.ndarray, mode: str = "night") -> np.ndarray:
        lut = self._gamma_lut_night if mode == "night" else self._gamma_lut_glare
        return cv2.LUT(gray, lut)

    def apply_clahe_and_integral_thresh(self, gray: np.ndarray, window_size: int = 19, c_offset: float = 8.0) -> np.ndarray:
        """Adaptive threshold using Integral Image (O(W*H) independent of window size)."""
        enhanced = self._clahe.apply(gray)
        h, w = enhanced.shape[:2]
        r = max(3, window_size // 2)
        padded = cv2.copyMakeBorder(enhanced, r, r, r, r, cv2.BORDER_REPLICATE)
        integ = cv2.integral(padded).astype(np.float64)

        y1 = np.arange(h)[:, None]
        y2 = y1 + (2 * r + 1)
        x1 = np.arange(w)[None, :]
        x2 = x1 + (2 * r + 1)
        area = float((2 * r + 1) * (2 * r + 1))
        local_sum = integ[y2, x2] - integ[y1, x2] - integ[y2, x1] + integ[y1, x1]
        local_mean = local_sum / area
        binary = np.where(enhanced.astype(np.float64) < (local_mean - c_offset), 255, 0).astype(np.uint8)
        return binary

    @staticmethod
    def _rotate_image(image: np.ndarray, angle: float) -> np.ndarray:
        h, w = image.shape[:2]
        center = (w / 2.0, h / 2.0)
        mat = cv2.getRotationMatrix2D(center, angle, 1.0)
        return cv2.warpAffine(image, mat, (w, h), flags=cv2.INTER_LINEAR, borderMode=cv2.BORDER_REPLICATE)

    def deskew_plate(self, crop: np.ndarray) -> Tuple[np.ndarray, float]:
        """Maximize horizontal projection variance across angles [-15..+15] step 3."""
        gray = cv2.cvtColor(crop, cv2.COLOR_BGR2GRAY) if crop.ndim == 3 else crop
        edges = cv2.Canny(gray, 50, 150)

        base_proj = np.sum(edges, axis=1, dtype=np.float64)
        base_var = float(np.var(base_proj))
        best_angle = 0.0
        best_var = base_var

        for angle in (-15, -12, -9, -6, -3, 3, 6, 9, 12, 15):
            rotated = self._rotate_image(edges, float(angle))
            proj = np.sum(rotated, axis=1, dtype=np.float64)
            var = float(np.var(proj))
            if var > best_var:
                best_var = var
                best_angle = float(angle)

        # Only rotate when projection variance genuinely improves (> 12%)
        if best_angle != 0.0 and base_var > 0 and (best_var / base_var) > 1.12:
            return self._rotate_image(crop, best_angle), best_angle
        return crop.copy(), 0.0

    @staticmethod
    def estimate_image_condition(gray: np.ndarray, skew_angle: float) -> int:
        """Return NhatKyVaoRa.DieuKienAnh (1:Day, 2:Night, 3:Glare, 4:Skewed, 5:Blurry/Dirty)."""
        mean_val = float(np.mean(gray))
        bright_ratio = float(np.mean(gray > 235))
        blur_score = float(cv2.Laplacian(gray, cv2.CV_64F).var())

        if mean_val < 70.0:
            return 2
        if mean_val > 215.0 or bright_ratio > 0.35:
            return 3
        if abs(skew_angle) >= 6.0:
            return 4
        if blur_score < 55.0:
            return 5
        return 1

    def preprocess_plate(self, crop: np.ndarray, enable_preprocess: bool = True) -> dict:
        gray = cv2.cvtColor(crop, cv2.COLOR_BGR2GRAY) if crop.ndim == 3 else crop.copy()
        if not enable_preprocess:
            return {
                "enhanced_crop": crop.copy(),
                "raw_crop": crop.copy(),
                "binary_crop": None,
                "skew_angle": 0.0,
                "image_condition": self.estimate_image_condition(gray, 0.0),
            }

        deskewed, angle = self.deskew_plate(crop)
        d_gray = cv2.cvtColor(deskewed, cv2.COLOR_BGR2GRAY) if deskewed.ndim == 3 else deskewed
        condition = self.estimate_image_condition(d_gray, angle)

        # Apply Gamma LUT rescue for dark/glare plates, CLAHE on L-channel for mild contrast boost
        enhanced = deskewed.copy()
        if condition == 2:
            l_fix = self.apply_gamma_lut(d_gray, mode="night")
            enhanced = cv2.cvtColor(l_fix, cv2.COLOR_GRAY2BGR)
        elif condition == 3:
            l_fix = self.apply_gamma_lut(d_gray, mode="glare")
            enhanced = cv2.cvtColor(l_fix, cv2.COLOR_GRAY2BGR)

        binary = self.apply_clahe_and_integral_thresh(d_gray)
        return {
            "enhanced_crop": enhanced,
            "raw_crop": crop.copy(),
            "binary_crop": binary,
            "skew_angle": angle,
            "image_condition": condition,
        }