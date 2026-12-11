"""Prediction service: time zones, input checks and the REST interface."""
import json

import joblib
import numpy as np
import pytest
from fastapi.testclient import TestClient

import api
import config
from conftest import MONDAY_8, local_ts
from features import SegmentFeatures
from historical import HistoricalLookup
from predict import TravelTimePredictor, to_dataset_clock
from preparation import Traversals

T = MONDAY_8


def test_departure_without_timezone_is_beijing_time():
    assert to_dataset_clock("2026-12-01T08:30") == local_ts(2026, 12, 1, 8, 30)


def test_departure_with_timezone_is_converted_to_beijing_time():
    assert to_dataset_clock("2026-12-01T00:30:00+00:00") == local_ts(2026, 12, 1, 8, 30)
    assert to_dataset_clock("2026-12-01T01:30:00+01:00") == local_ts(2026, 12, 1, 8, 30)


@pytest.fixture
def model_store(net, tmp_path, monkeypatch):
    """A minimal model set (historical model, no network needed) marked as LATEST."""
    run = tmp_path / "test-run"
    run.mkdir()
    trav = Traversals(np.array([0, 0, 1, 1, 2, 2]), np.full(6, T), np.array([10., 10., 20., 20., 30., 30.]))
    hist = HistoricalLookup(net, "weekpart", 60, 2).fit(trav)
    feats = SegmentFeatures(hist)
    X_raw, _ = feats.raw(trav.segment, trav.entry_ts)
    feats.fit_scaler(X_raw)
    net.save(run / "network.npz")
    hist.save(run / "historical.npz")
    (run / "features.json").write_text(json.dumps(feats.to_json()))
    joblib.dump({"name": "historical", "estimator": None}, run / "model.joblib")
    (tmp_path / "LATEST").write_text("test-run")
    monkeypatch.setattr(config, "MODEL_STORE", str(tmp_path))
    monkeypatch.setattr(api, "_predictor", None)
    return tmp_path


ROUTE = [{"segment_id": "0", "from_fraction": 0.5, "to_fraction": 1.0},
         {"segment_id": "1", "from_fraction": 0.0, "to_fraction": 1.0}]


def test_predictor_adds_up_the_route(model_store):
    result = TravelTimePredictor().predict(ROUTE, "2009-03-09T08:00")        # a Monday, 08:00
    assert result["travel_time_seconds"] == pytest.approx(0.5 * 10 + 20)
    assert result["segments"] == 2 and result["model"] == "historical"


def test_predictor_rejects_unknown_segments_and_bad_fractions(model_store):
    p = TravelTimePredictor()
    with pytest.raises(ValueError):
        p.predict([{"segment_id": "999"}])
    with pytest.raises(ValueError):
        p.predict([{"segment_id": "0", "from_fraction": 0.8, "to_fraction": 0.2}])


def test_api_predicts_a_route(model_store):
    with TestClient(api.app) as client:
        assert client.get("/health").json()["status"] == "ok"
        r = client.post("/predict", json={"departure_time": "2009-03-09T08:00:00", "segments": ROUTE})
    assert r.status_code == 200
    assert r.json()["travel_time_seconds"] == pytest.approx(25.0)


def test_api_rejects_invalid_input_with_422(model_store):
    with TestClient(api.app) as client:
        unknown = client.post("/predict", json={"segments": [{"segment_id": "999"}]})
        out_of_range = client.post("/predict", json={"segments": [{"segment_id": "0", "to_fraction": 1.5}]})
    assert unknown.status_code == 422 and out_of_range.status_code == 422


def test_api_without_a_trained_model_answers_503(tmp_path, monkeypatch):
    monkeypatch.setattr(config, "MODEL_STORE", str(tmp_path))
    monkeypatch.setattr(api, "_predictor", None)
    with TestClient(api.app) as client:
        r = client.get("/health")
    assert r.status_code == 503
    assert "No trained model" in r.json()["detail"]
