from typing import List, Optional
from pydantic import BaseModel, Field


class HealthResponse(BaseModel):
    status: str = "ok"
    service: str = "alpr-ai-service"
    detector: str = "yolo-v9-t-384-license-plate-end2end"
    ocr: str = "cct-xs-v2-global-model"


class CandidatePlate(BaseModel):
    plate: str
    distance: int


class RecognizeResponse(BaseModel):
    detected: bool
    raw_ocr: str = ""
    post_processed_plate: str = ""
    final_plate: str = ""
    confidence: float = Field(default=0.0, ge=0.0, le=100.0)
    latency_ms: int = Field(default=0, ge=0)
    image_condition: int = Field(default=1, ge=1, le=5)
    plate_format: int = Field(default=1, ge=1, le=3)
    vehicle_type_code: str = "LP01"
    fuel_type: int = Field(default=1, ge=0, le=3)
    dominant_color: str = "Kh\u00e1c"
    bbox: List[int] = Field(default_factory=list)
    dual_candidates: List[str] = Field(default_factory=list)
    top_candidates: List[CandidatePlate] = Field(default_factory=list)
    crop_image_base64: Optional[str] = None
    annotated_image_base64: Optional[str] = None


class VideoGateEvent(RecognizeResponse):
    frame_hits: int = Field(default=1, ge=1)
    first_seen_sec: float = Field(default=0.0, ge=0.0)
    last_seen_sec: float = Field(default=0.0, ge=0.0)


class VideoRecognizeResponse(BaseModel):
    total_video_frames: int = Field(default=0, ge=0)
    sampled_frames: int = Field(default=0, ge=0)
    detected_frames: int = Field(default=0, ge=0)
    deduplicated_count: int = Field(default=0, ge=0)
    sample_fps: float = Field(default=3.0, ge=0.0)
    cooldown_sec: float = Field(default=7.0, ge=0.0)
    latency_ms: int = Field(default=0, ge=0)
    events: List[VideoGateEvent] = Field(default_factory=list)
    best_annotated_image_base64: Optional[str] = None
    best_crop_image_base64: Optional[str] = None


class BenchmarkItem(BaseModel):
    filename: str
    detected: bool
    raw_ocr: str
    post_processed_plate: str
    confidence: float
    latency_ms: int
    image_condition: int
    vehicle_type_code: str
    plate_format: int


class BenchmarkResponse(BaseModel):
    total: int
    detected_count: int
    valid_vn_format_count: int
    avg_latency_ms: float
    items: List[BenchmarkItem]