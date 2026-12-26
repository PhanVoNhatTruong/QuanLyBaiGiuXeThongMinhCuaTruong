import json
from typing import List, Optional
import cv2
import numpy as np
from fastapi import FastAPI, File, Form, HTTPException, UploadFile
from fastapi.middleware.cors import CORSMiddleware

from alpr_ai_service.app.core.pipeline import AlprGatePipeline
from alpr_ai_service.app.schemas import HealthResponse, RecognizeResponse

app = FastAPI(
    title="NTU Smart Parking - ALPR Service",
    version="1.0.0",
    description="Dịch vụ nhận diện biển số ảnh tĩnh (YOLOv9 + ONNX OCR + chuẩn hóa biển số VN)",
)

app.add_middleware(
    CORSMiddleware,
    allow_origins=[
        "http://localhost:5555",
        "http://127.0.0.1:5555",
        "https://localhost:5556",
        "http://localhost:5000",
        "http://127.0.0.1:5000",
    ],
    allow_credentials=True,
    allow_methods=["*"],
    allow_headers=["*"],
)

_pipeline: Optional[AlprGatePipeline] = None


def get_pipeline() -> AlprGatePipeline:
    global _pipeline
    if _pipeline is None:
        _pipeline = AlprGatePipeline()
    return _pipeline


@app.get("/health", response_model=HealthResponse)
def health() -> HealthResponse:
    return HealthResponse()


@app.post("/api/v1/recognize", response_model=RecognizeResponse)
async def recognize(
    file: UploadFile = File(...),
    gate_code: str = Form("CONG01"),
    direction: int = Form(1),
    enable_preprocess: bool = Form(True),
    enable_fsm: bool = Form(True),
    active_plates_json: str = Form("[]"),
) -> RecognizeResponse:
    raw_bytes = await file.read()
    if not raw_bytes:
        raise HTTPException(status_code=400, detail="Tệp ảnh tải lên bị rỗng.")

    arr = np.frombuffer(raw_bytes, dtype=np.uint8)
    img = cv2.imdecode(arr, cv2.IMREAD_COLOR)
    if img is None:
        raise HTTPException(status_code=400, detail="Định dạng ảnh không hợp lệ hoặc tệp bị lỗi.")

    try:
        active_plates: List[str] = json.loads(active_plates_json) if active_plates_json else []
        if not isinstance(active_plates, list):
            active_plates = []
    except Exception:
        active_plates = []

    res = get_pipeline().process_image(
        img,
        enable_preprocess=enable_preprocess,
        enable_fsm=enable_fsm,
        active_plates=active_plates,
        include_images=True,
    )
    return RecognizeResponse(**res)
