"""
Travel Time Prediction: System Interface (IPrediction, report 4.2.4).
REST/JSON service the C# backend calls after Dijkstra has found the route.

  cd ml/src
  uvicorn api:app --port 8001

POST /predict
  {"departure_time": "2026-12-01T08:30:00",
   "segments": [{"segment_id": "10", "from_fraction": 0.5, "to_fraction": 1.0}, ...]}
  -> {"travel_time_seconds": 412.7, "segments": 3, "fallback_segments": 0, "model": "mlp", ...}

The segments list is exactly the `segments` array the backend's /travel-time already builds.
"""
from __future__ import annotations

from contextlib import asynccontextmanager
from datetime import datetime
from typing import List, Optional

from fastapi import FastAPI, HTTPException
from pydantic import BaseModel, Field

from predict import TravelTimePredictor

_predictor: Optional[TravelTimePredictor] = None
NO_MODEL = "No trained model found. Run training first (python train.py, or docker compose run --rm ml-train)."


def predictor() -> TravelTimePredictor:
    """Loads the model set in models/LATEST on first use; 503 if none has been trained yet."""
    global _predictor
    if _predictor is None:
        try:
            _predictor = TravelTimePredictor()
        except FileNotFoundError:
            raise HTTPException(status_code=503, detail=NO_MODEL)
    return _predictor


class Segment(BaseModel):
    segment_id: str
    from_fraction: float = Field(0.0, ge=0, le=1)
    to_fraction: float = Field(1.0, ge=0, le=1)


class PredictRequest(BaseModel):
    departure_time: Optional[datetime] = None
    segments: List[Segment]


@asynccontextmanager
async def lifespan(_app):
    try:
        predictor()                   # load the model once at startup
    except HTTPException:
        print(NO_MODEL, flush=True)   # keep running; /health and /predict answer 503 until trained
    yield


app = FastAPI(title="Travel time prediction (ML)", lifespan=lifespan)


@app.get("/health")
def health():
    p = predictor()
    return {"status": "ok", "model": p.model_name, "model_set": p.model_dir.replace("\\", "/").split("/")[-1]}


@app.post("/predict")
def predict(request: PredictRequest):
    try:
        return predictor().predict([segment.model_dump() for segment in request.segments],
                                   request.departure_time)
    except ValueError as error:
        raise HTTPException(status_code=422, detail=str(error))
