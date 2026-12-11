"""
Shared test fixtures: a tiny hand-made road network and helpers to build trips.
The tests need no database, no csv files and no trained model.

Run from the ml folder:   python -m pytest
"""
import os
import sys
from datetime import datetime, timezone

import numpy as np
import pytest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), "..", "src"))

import config  # noqa: E402
from data_access import RoadNetwork, TripBatch  # noqa: E402

CLS = {name: i for i, name in enumerate(config.HIGHWAY_CLASSES)}


def local_ts(year, month, day, hour=0, minute=0):
    """Dataset clock: Beijing wall-clock time stored as if it were UTC."""
    return datetime(year, month, day, hour, minute, tzinfo=timezone.utc).timestamp()


# Monday 2 March 2009, 08:00 Beijing time (inside the data period)
MONDAY_8 = local_ts(2009, 3, 2, 8)


@pytest.fixture
def net():
    """
    Nodes 1-2-3-4-5 in a line, plus one reverse edge.
      fid 0: 1->2  100 m  primary      maxspeed 50
      fid 1: 2->3  200 m  residential
      fid 2: 3->4  300 m  residential
      fid 3: 4->5  100 m  motorway
      fid 4: 2->1  100 m  primary
      fid 5: 5->6   50 m  unknown      (never observed)
    """
    return RoadNetwork(
        edge_u=np.array([1, 2, 3, 4, 2, 5]),
        edge_v=np.array([2, 3, 4, 5, 1, 6]),
        length=np.array([100.0, 200.0, 300.0, 100.0, 100.0, 50.0]),
        road_class=np.array([CLS["primary"], CLS["residential"], CLS["residential"],
                             CLS["motorway"], CLS["primary"], CLS["unknown"]], dtype=np.int8),
        maxspeed=np.array([50, np.nan, np.nan, np.nan, np.nan, np.nan], dtype=np.float32),
    )


def make_trips(trips):
    """
    trips: list of dicts with keys start, end, segs [(fid, enter, duration), ...] and optional
    dataset (0 train / 1 valid / 2 test), start_off, end_off.
    """
    lens = [len(t["segs"]) for t in trips]
    flat = [s for t in trips for s in t["segs"]]
    return TripBatch(
        dataset=np.array([t.get("dataset", 0) for t in trips], dtype=np.int8),
        start_ts=np.array([t["start"] for t in trips], dtype=np.float64),
        end_ts=np.array([t["end"] for t in trips], dtype=np.float64),
        start_off=np.array([t.get("start_off", 0.0) for t in trips], dtype=np.float64),
        end_off=np.array([t.get("end_off", 0.0) for t in trips], dtype=np.float64),
        edge_ptr=np.concatenate([[0], np.cumsum(lens)]).astype(np.int64),
        edge_id=np.array([s[0] for s in flat], dtype=np.int64),
        edge_enter=np.array([s[1] for s in flat], dtype=np.float64),
        edge_dur=np.array([s[2] for s in flat], dtype=np.float32),
    )
